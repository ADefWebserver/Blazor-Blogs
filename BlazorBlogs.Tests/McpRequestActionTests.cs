using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using BlazorBlogs.Mcp.Requests;
using BlazorBlogs.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace BlazorBlogs.Tests;

/// <summary>The request_ tools of each area: nothing changes before the approval, and the right thing after it.</summary>
public sealed class McpRequestActionTests
{
    // Media

    [Fact]
    public async Task AMediaFolder_IsDeletedAfterApproval()
    {
        await using var site = await TestSite.StartAsync();
        await site.Assistant.GetAsync("create_media_folder", new { name = "trip" });
        await SaveImageAsync(site, "a.png");
        await SaveImageAsync(site, "b.png");
        await site.Host.AddAsync(new Blogs
        {
            BlogId = 1, BlogTitle = "", BlogSummary = "", BlogUserName = "", BlogContent = "<img src=\"uploads/trip/a.png\">"
        });

        var id = await site.AskAsync("request_delete_media", new { path = "uploads/trip/", reason = "Old" });
        var request = await site.GetRequestAsync(id);
        Assert.Equal(1, (await site.Assistant.GetAsync("list_media")).GetProperty("total").GetInt32());
        await site.Browser.ApproveAsync(id);

        Assert.Equal("Delete the folder uploads/trip with 2 files", request.Summary);
        Assert.Contains("still used", request.Warnings[0]);
        Assert.Contains(request.Changes, x => x is { Label: "Used in", Before: "posts 1" });
        Assert.Contains("uploads/trip/b.png", request.Changes.Single(x => x.Label == "Files").Before);
        Assert.Equal("Done", (await site.GetRequestAsync(id)).Status);
        Assert.Equal(0, (await site.Assistant.GetAsync("list_media")).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task AFolderWithANewFile_MakesTheRequestStale()
    {
        await using var site = await TestSite.StartAsync();
        await site.Assistant.GetAsync("create_media_folder", new { name = "trip" });
        var id = await site.AskAsync("request_delete_media", new { path = "uploads/trip", reason = "Old" });
        await SaveImageAsync(site, "new.png");

        await site.Browser.ApproveAsync(id);

        Assert.Equal("Stale", (await site.GetRequestAsync(id)).Status);
        Assert.Equal(1, (await site.Assistant.GetAsync("list_media")).GetProperty("total").GetInt32());
    }

    [Theory]
    [InlineData("uploads", "validation_failed")]
    [InlineData("uploads/../themes", "validation_failed")]
    [InlineData("uploads/none.png", "not_found")]
    public async Task AWrongMediaPath_StoresNoRequest(string path, string code)
    {
        await using var site = await TestSite.StartAsync();

        var reply = await site.Assistant.CallAsync("request_delete_media", new { path, reason = "x" });

        Assert.Equal(code, reply.Code);
        Assert.Equal(0, await site.Host.DbAsync(x => x.McpRequests.CountAsync()));
    }

    // Downloads

    [Fact]
    public async Task ADownload_CanBeChangedListedAndDeleted()
    {
        await using var site = await TestSite.StartAsync();
        await AddDownloadAsync(site);
        var file = Path.Combine(site.Host.UserContent, "private", "downloads", "stored.zip");

        var read = await site.Assistant.GetAsync("get_download", new { downloadId = 8 });
        var version = read.GetProperty("version").GetString();
        var changed = await site.Assistant.GetAsync(
            "update_download", new { downloadId = 8, version, price = 9.999, description = "New" });
        var stale = await site.Assistant.CallAsync("update_download", new { downloadId = 8, version, title = "x" });
        var bad = await site.Assistant.CallAsync(
            "update_download", new { downloadId = 8, version = changed.GetProperty("version").GetString(), price = -1 });
        var list = await site.Assistant.GetAsync("list_downloads");
        var before = await site.Host.DbAsync(x => x.McpAuditLog.Where(y => y.Tool == "update_download" && y.Outcome == "Ok").Select(y => y.BeforeJson).SingleAsync());
        var id = await site.AskAsync("request_delete_download", new { downloadId = 8, reason = "Old" });
        Assert.True(File.Exists(file));
        await site.Browser.ApproveAsync(id);

        Assert.Equal(10.00m, changed.GetProperty("price").GetDecimal());
        Assert.Equal("Plan", changed.GetProperty("title").GetString());
        Assert.Equal("stale", stale.Code);
        Assert.Equal("validation_failed", bad.Code);
        Assert.Equal(1, list.GetProperty("total").GetInt32());
        Assert.Contains("\"description\":\"Old\"", before);
        Assert.Equal("Done", (await site.GetRequestAsync(id)).Status);
        Assert.Equal(0, await site.Host.DbAsync(x => x.Files.CountAsync()));
        Assert.Equal(0, await site.Host.DbAsync(x => x.FilePurchases.CountAsync()));
        Assert.False(File.Exists(file));
    }

    [Theory]
    [InlineData("Paid")]
    [InlineData("Refunded")]
    public async Task ADownloadWithPurchases_CannotBeDeletedInAnyWay(string status)
    {
        await using var site = await TestSite.StartAsync();
        await AddDownloadAsync(site);
        var early = await site.AskAsync("request_delete_download", new { downloadId = 8, reason = "Old" });
        await site.Host.WithAsync<BlazorBlogsContext>(async x =>
        {
            (await x.FilePurchases.SingleAsync()).Status = status;
            await x.SaveChangesAsync();
        });

        var refused = await site.Assistant.CallAsync("request_delete_download", new { downloadId = 8, reason = "Old" });
        await site.Browser.ApproveAsync(early);
        var page = await Assert.ThrowsAsync<BlazorBlogs.Mcp.McpToolException>(() =>
            site.Host.WithAsync<DownloadAdministrationService>(x => x.DeleteAsync(8, default)));

        Assert.Equal("conflict", refused.Code);
        Assert.Contains((await site.GetRequestAsync(early)).Status, new[] { "Stale", "Failed" });
        Assert.Equal("This file has purchases and cannot be deleted.", page.Message);
        Assert.Equal(1, await site.Host.DbAsync(x => x.Files.CountAsync()));
        Assert.True(File.Exists(Path.Combine(site.Host.UserContent, "private", "downloads", "stored.zip")));
    }

    [Theory]
    [InlineData("plan.zip", "Plan", "4.50", HttpStatusCode.OK)]
    [InlineData("plan.zip", "", "0", HttpStatusCode.OK)]
    [InlineData("plan.txt", "Plan", "0", HttpStatusCode.BadRequest)]
    [InlineData("plan.zip", "Plan", "-1", HttpStatusCode.BadRequest)]
    [InlineData("plan.zip", "Plan", "x", HttpStatusCode.BadRequest)]
    public async Task TheUploadOfTheDownloadsPage_WorksAsBefore(string name, string title, string price, HttpStatusCode expected)
    {
        await using var site = await TestSite.StartAsync();

        using var response = await site.Browser.PostAsync(
            $"/api/upload/single?FileTitle={title}&Price={price}", file: (name, TestFiles.Zip(("a.txt", "x"))));

        Assert.Equal(expected, response.StatusCode);
        var files = await site.Host.DbAsync(x => x.Files.ToListAsync());
        if (expected != HttpStatusCode.OK)
        {
            Assert.Empty(files);
            return;
        }

        var file = Assert.Single(files);
        Assert.Equal(title == "" ? "[Unknown]" : title, file.FileName);
        Assert.Equal(decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture), file.Price);
        Assert.Equal(file.FileId, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("fileId").GetInt32());
    }

    // Purchases

    [Fact]
    public async Task APurchase_ShowsTheWholeAddressOnlyWhenItIsRead()
    {
        await using var site = await TestSite.StartAsync();
        await AddDownloadAsync(site, "Paid");

        var list = await site.Assistant.GetAsync("list_purchases", new { status = "paid" });
        var none = await site.Assistant.GetAsync("list_purchases", new { status = "Refunded" });
        var unknown = await site.Assistant.CallAsync("list_purchases", new { status = "Nope" });
        var purchase = await site.Assistant.GetAsync("get_purchase", new { purchaseId = 12 });
        var audits = await site.Host.DbAsync(x => x.McpAuditLog.Where(y => y.Tool.EndsWith("purchase") || y.Tool == "list_purchases").ToListAsync());

        Assert.Equal("j***@e***.com", list.GetProperty("purchases")[0].GetProperty("untrusted").GetProperty("buyerEmail").GetString());
        Assert.DoesNotContain("jane", list.GetRawText());
        Assert.Equal(0, none.GetProperty("total").GetInt32());
        Assert.Equal("validation_failed", unknown.Code);
        Assert.Equal("jane@example.com", purchase.GetProperty("untrusted").GetProperty("buyerEmail").GetString());
        Assert.DoesNotContain("secret-link", purchase.GetRawText());
        Assert.True(audits.Count >= 3);
        Assert.DoesNotContain(audits, x => x.Summary.Contains("jane"));
    }

    [Fact]
    public async Task APurchase_IsSentAgainAfterApproval()
    {
        await using var site = await TestSite.StartAsync(withMail: true);
        await AddDownloadAsync(site, "Paid");

        var id = await site.AskAsync("request_resend_purchase", new { purchaseId = 12, reason = "The buyer lost the link" });
        var request = await site.GetRequestAsync(id);
        Assert.Empty(site.Mail.Messages);
        await site.Browser.ApproveAsync(id);

        Assert.Equal("Send the download links of purchase 12 to j***@e***.com again", request.Summary);
        Assert.Contains("12: Plan", request.Changes.Single(x => x.Label == "Purchases").Before);
        Assert.Equal("Done", (await site.GetRequestAsync(id)).Status);
        Assert.Equal(["jane@example.com"], site.Mail.Recipients);
    }

    [Fact]
    public async Task AMailServerThatRefuses_MakesTheResendFail()
    {
        await using var site = await TestSite.StartAsync(withMail: true);
        await AddDownloadAsync(site, "Paid");
        site.Mail.Refuses = _ => true;
        var id = await site.AskAsync("request_resend_purchase", new { purchaseId = 12, reason = "x" });

        await site.Browser.ApproveAsync(id);

        var request = await site.GetRequestAsync(id);
        Assert.Equal("Failed", request.Status);
        Assert.Contains("1 failed", request.Error);
    }

    [Fact]
    public async Task AResend_NeedsAPaidPurchaseAndEmailSettings()
    {
        await using var site = await TestSite.StartAsync();
        await AddDownloadAsync(site);

        var notConfigured = await site.Assistant.CallAsync("request_resend_purchase", new { purchaseId = 12, reason = "x" });
        await site.SetUpMailAsync();
        var notPaid = await site.Assistant.CallAsync("request_resend_purchase", new { purchaseId = 12, reason = "x" });

        Assert.Equal("not_configured", notConfigured.Code);
        Assert.Equal("conflict", notPaid.Code);
    }

    private static Task SaveImageAsync(TestSite site, string name) =>
        site.Host.WithAsync<MediaLibraryService>(x =>
            x.SaveImageAsync(new MemoryStream(TestFiles.Png), name, "uploads/trip", default));

    private static async Task AddDownloadAsync(TestSite site, string purchaseStatus = "Pending")
    {
        var folder = Directory.CreateDirectory(Path.Combine(site.Host.UserContent, "private", "downloads"));
        await File.WriteAllBytesAsync(Path.Combine(folder.FullName, "stored.zip"), TestFiles.Zip(("a.txt", "x")));
        await site.Host.AddAsync(
            new Files
            {
                FileId = 8, FileName = "Plan", FilePath = "stored.zip", OriginalFileName = "plan.zip", Price = 5, Description = "Old"
            },
            new FilePurchases
            {
                Id = 12, FileId = 8, UserId = "buyer", BuyerEmail = "jane@example.com", Status = purchaseStatus,
                Amount = 5, Currency = "usd", StripeSessionId = "cs_test_1", DownloadToken = "secret-link"
            });
    }

    private sealed class TestSite(McpTestHost host, LoopbackSmtpServer mail, TestAssistant assistant, TestBrowser browser)
        : IAsyncDisposable
    {
        public McpTestHost Host => host;
        public LoopbackSmtpServer Mail => mail;
        public TestAssistant Assistant => assistant;
        public TestBrowser Browser => browser;

        public static async Task<TestSite> StartAsync(bool withMail = false)
        {
            var host = await McpTestHost.StartAsync();
            var site = new TestSite(
                host, new LoopbackSmtpServer(), await host.ConnectAsync(), await TestBrowser.SignInAsync(host));
            if (withMail)
                await site.SetUpMailAsync();
            return site;
        }

        public async Task SetUpMailAsync()
        {
            await host.SetSettingAsync("SMTPServer", mail.Address);
            await host.SetSettingAsync("SMTPFromEmail", "site@example.com");
            await host.SetSettingAsync("SiteBaseUrl", "https://blog.example.com");
        }

        public async Task<Guid> AskAsync(string tool, object arguments) =>
            (await assistant.GetAsync(tool, arguments)).GetProperty("requestId").GetGuid();

        public Task<McpRequestInfo> GetRequestAsync(Guid id) =>
            host.WithAsync<McpRequestService, McpRequestInfo>(x => x.GetAsync(id, null, default));

        public async ValueTask DisposeAsync()
        {
            browser.Dispose();
            await assistant.DisposeAsync();
            await host.DisposeAsync();
            await mail.DisposeAsync();
        }
    }
}
