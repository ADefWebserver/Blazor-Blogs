using System.Net;
using System.Text.Json;
using BlazorBlogs.Data.Models;
using BlazorBlogs.Mcp;
using BlazorBlogs.Tests.Support;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BlazorBlogs.Tests;

public sealed class McpUploadTests
{
    [Fact]
    public async Task AnImage_ArrivesInItsFolder()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        using var browser = await TestBrowser.SignInAsync(host);
        await assistant.GetAsync("create_media_folder", new { name = "trip" });

        var link = await assistant.GetAsync("create_upload_link", new { kind = "image", folder = "uploads/trip" });
        var id = link.GetProperty("uploadId").GetGuid();
        var waiting = await assistant.GetAsync("get_upload", new { uploadId = id });
        await UploadAsync(browser, id, "beach.png", TestFiles.Png);
        var done = await assistant.GetAsync("get_upload", new { uploadId = id });
        var media = await assistant.GetAsync("list_media", new { folder = "uploads/trip" });
        var audit = await host.DbAsync(x => x.McpAuditLog.SingleAsync(y => y.Tool == "upload_image"));

        Assert.Equal($"https://localhost/assistants/uploads/{id}", link.GetProperty("uploadUrl").GetString());
        Assert.Equal("Waiting", waiting.GetProperty("status").GetString());
        Assert.Equal("Done", done.GetProperty("status").GetString());
        Assert.Equal("uploads/trip/beach.png", done.GetProperty("result").GetProperty("path").GetString());
        Assert.False(done.TryGetProperty("uploadUrl", out _));
        Assert.Equal("uploads/trip/beach.png", Assert.Single(media.GetProperty("items").EnumerateArray()).GetProperty("path").GetString());
        Assert.Equal("Ok", audit.Outcome);
        Assert.Equal(id, audit.ReferenceId);
        Assert.Equal(assistant.TokenId, audit.TokenId);
        Assert.Contains("by admin", audit.Summary);
    }

    [Fact]
    public async Task ADownload_GetsTheDetailsOfTheAssistant()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        using var browser = await TestBrowser.SignInAsync(host);
        var id = await CreateAsync(assistant, new { kind = "download", title = "Garden plan", price = 4.5, description = "All beds" });

        await UploadAsync(browser, id, "plan.zip", TestFiles.Zip(("a.txt", "x")));

        var result = (await assistant.GetAsync("get_upload", new { uploadId = id })).GetProperty("result");
        var download = await assistant.GetAsync("get_download", new { downloadId = result.GetProperty("downloadId").GetInt32() });
        var file = await host.DbAsync(x => x.Files.SingleAsync());
        Assert.Equal("Garden plan", download.GetProperty("title").GetString());
        Assert.Equal(4.5m, download.GetProperty("price").GetDecimal());
        Assert.Equal("All beds", download.GetProperty("description").GetString());
        Assert.Equal("plan.zip", file.OriginalFileName);
        Assert.True(File.Exists(Path.Combine(host.UserContent, "private", "downloads", file.FilePath)));
    }

    [Fact]
    public async Task ATheme_StaysInactive()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        using var browser = await TestBrowser.SignInAsync(host);
        var id = await CreateAsync(assistant, new { kind = "theme" });

        await UploadAsync(browser, id, "theme.zip", TestFiles.Theme());

        var upload = await assistant.GetAsync("get_upload", new { uploadId = id });
        Assert.Equal("Done", upload.GetProperty("status").GetString());
        Assert.Equal("Example", upload.GetProperty("result").GetProperty("name").GetString());
        Assert.Equal(1, await host.DbAsync(x => x.ThemePackages.CountAsync()));
        Assert.True(string.IsNullOrEmpty(await host.GetSettingAsync("ActiveThemePackageId")));
    }

    [Theory]
    [InlineData("image", "a.svg")]
    [InlineData("image", "a.png")]
    [InlineData("download", "a.zip")]
    [InlineData("download", "a.txt")]
    [InlineData("theme", "a.zip")]
    public async Task AWrongFile_LeavesTheLinkOpen(string kind, string name)
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        using var browser = await TestBrowser.SignInAsync(host);
        var id = await CreateAsync(assistant, new { kind });

        await UploadAsync(browser, id, name, TestFiles.Svg);
        var wrong = await assistant.GetAsync("get_upload", new { uploadId = id });
        var (rightName, right) = kind switch
        {
            "image" => ("a.png", TestFiles.Png),
            "theme" => ("a.zip", TestFiles.Theme()),
            _ => ("a.zip", TestFiles.Zip(("a.txt", "x")))
        };
        await UploadAsync(browser, id, rightName, right);
        var done = await assistant.GetAsync("get_upload", new { uploadId = id });

        Assert.Equal("Waiting", wrong.GetProperty("status").GetString());
        Assert.NotEmpty(wrong.GetProperty("error").GetString()!);
        Assert.Equal("Done", done.GetProperty("status").GetString());
        Assert.False(done.TryGetProperty("error", out _));
        Assert.Equal(
            ["validation_failed", "Ok"],
            await host.DbAsync(x => x.McpAuditLog.Where(y => y.Tool == $"upload_{kind}").OrderBy(y => y.AuditId).Select(y => y.Outcome).ToListAsync()));
    }

    [Fact]
    public async Task NoFile_LeavesTheLinkOpen()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        using var browser = await TestBrowser.SignInAsync(host);
        var id = await CreateAsync(assistant, new { kind = "image" });

        using var response = await browser.PostAsync($"/api/assistants/uploads/{id}");

        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal("Choose a file.", (await GetAsync(host, id)).Error);
        Assert.Equal("Waiting", (await GetAsync(host, id)).Status);
    }

    [Fact]
    public async Task ALink_WorksOnce()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        using var browser = await TestBrowser.SignInAsync(host);
        var id = await CreateAsync(assistant, new { kind = "image" });

        await UploadAsync(browser, id, "first.png", TestFiles.Png);
        await UploadAsync(browser, id, "second.png", TestFiles.Png);

        var media = await assistant.GetAsync("list_media");
        Assert.Equal("uploads/first.png", Assert.Single(media.GetProperty("items").EnumerateArray()).GetProperty("path").GetString());
        Assert.Contains("first.png", (await GetAsync(host, id)).ResultJson);
    }

    [Fact]
    public async Task ADoubleClick_StoresOneFile()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        using var browser = await TestBrowser.SignInAsync(host);
        var id = await CreateAsync(assistant, new { kind = "image" });

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => UploadAsync(browser, id, "beach.png", TestFiles.Png)));

        Assert.Equal(1, (await assistant.GetAsync("list_media")).GetProperty("total").GetInt32());
        Assert.Equal("Done", (await GetAsync(host, id)).Status);
    }

    [Theory]
    [InlineData("expired", "Expired")]
    [InlineData("revoked", "Cancelled")]
    [InlineData("demoted", "Cancelled")]
    public async Task ALinkThatIsNoLongerValid_StoresNothing(string change, string status)
    {
        await using var host = await McpTestHost.StartAsync();
        var asker = await host.AddUserAsync("asker");
        await using var assistant = await host.ConnectAsync(userId: asker);
        var id = await CreateAsync(assistant, new { kind = "image" });

        if (change == "expired")
            host.Clock.Advance(TimeSpan.FromMinutes(61));
        else if (change == "revoked")
            await host.WithAsync<McpTokenService>(x => x.RevokeAsync(assistant.TokenId));
        else
            await host.ChangeUserAsync(asker, (users, user) => users.RemoveFromRoleAsync(user, "Administrators"));
        using var browser = await TestBrowser.SignInAsync(host);
        await UploadAsync(browser, id, "a.png", TestFiles.Png);

        Assert.Equal(status, (await GetAsync(host, id)).Status);
        Assert.False(File.Exists(Path.Combine(host.UserContent, "public", "uploads", "a.png")));
    }

    [Fact]
    public async Task TheWebsite_ChecksWhoUploads()
    {
        await using var host = await McpTestHost.StartAsync();
        var former = await host.AddUserAsync("former");
        var reader = await host.AddUserAsync("reader", administrator: false);
        await using var assistant = await host.ConnectAsync();
        var id = await CreateAsync(assistant, new { kind = "image" });
        var path = $"/api/assistants/uploads/{id}";
        using var browser = await TestBrowser.SignInAsync(host);
        using var formerBrowser = await TestBrowser.SignInAsync(host, former);
        using var readerBrowser = await TestBrowser.SignInAsync(host, reader);
        await host.ChangeUserAsync(former, (users, user) => users.RemoveFromRoleAsync(user, "Administrators"));
        var file = ("a.png", TestFiles.Png);

        using var withoutToken = await browser.PostAsync(path, withToken: false, file);
        using var fromFormer = await formerBrowser.PostAsync(path, file: file);
        using var fromReader = await readerBrowser.PostAsync(path, file: file);
        using var notSignedIn = await host.CreateClient().PostAsync(path, null);
        using var unknown = await browser.PostAsync($"/api/assistants/uploads/{Guid.NewGuid()}", file: file);

        Assert.Equal(HttpStatusCode.BadRequest, withoutToken.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, fromFormer.StatusCode);
        Assert.NotEqual(HttpStatusCode.SeeOther, fromReader.StatusCode);
        Assert.NotEqual(HttpStatusCode.SeeOther, notSignedIn.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("Waiting", (await GetAsync(host, id)).Status);
    }

    [Fact]
    public async Task AnUploadOfAnotherUser_IsNotVisible()
    {
        await using var host = await McpTestHost.StartAsync();
        var second = await host.AddUserAsync("second");
        await using var mine = await host.ConnectAsync();
        await using var theirs = await host.ConnectAsync(userId: second);
        var id = await CreateAsync(mine, new { kind = "image" });

        Assert.Equal("not_found", (await theirs.CallAsync("get_upload", new { uploadId = id })).Code);
    }

    [Theory]
    [InlineData("""{"kind":"video"}""")]
    [InlineData("""{"kind":"image","folder":"themes"}""")]
    [InlineData("""{"kind":"image","folder":"uploads/none"}""")]
    [InlineData("""{"kind":"image","title":"x"}""")]
    [InlineData("""{"kind":"image","price":1}""")]
    [InlineData("""{"kind":"theme","folder":"uploads"}""")]
    [InlineData("""{"kind":"download","price":-1}""")]
    [InlineData("""{"kind":"download","price":100000000}""")]
    public async Task WrongDetails_CreateNoLink(string arguments)
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();

        var reply = await assistant.CallAsync("create_upload_link", JsonSerializer.Deserialize<JsonElement>(arguments));

        Assert.Contains(reply.Code, new[] { "validation_failed", "not_found" });
        Assert.Equal(0, await host.DbAsync(x => x.McpUploads.CountAsync()));
    }

    private static async Task<Guid> CreateAsync(TestAssistant assistant, object arguments) =>
        (await assistant.GetAsync("create_upload_link", arguments)).GetProperty("uploadId").GetGuid();

    private static async Task UploadAsync(TestBrowser browser, Guid id, string name, byte[] content)
    {
        using var response = await browser.PostAsync($"/api/assistants/uploads/{id}", file: (name, content));
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal($"/assistants/uploads/{id}", response.Headers.Location!.OriginalString);
    }

    private static Task<McpUploadInfo> GetAsync(McpTestHost host, Guid id) =>
        host.WithAsync<McpUploadService, McpUploadInfo>(x => x.GetAsync(id, null, default));
}
