using System.Text;
using System.Text.Json;
using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using BlazorBlogs.Mcp;
using BlazorBlogs.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace BlazorBlogs.Tests;

public sealed class McpContentToolTests
{
    private const string Script = "<script>alert(1)</script>";

    [Fact]
    public async Task APost_CanBeCreatedReadAndListed()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        var garden = (await assistant.GetAsync("create_category", new { title = "Garden" })).GetProperty("categoryId").GetInt32();
        await assistant.GetAsync("create_category", new { title = "Other", description = "All else" });

        var created = await assistant.GetAsync("create_post", new
        {
            title = " Garden news ",
            contentHtml = "<p>It opens in <b>May</b> &amp; June.</p>",
            summaryHtml = "<p>News</p>",
            date = "2026-05-04T09:30:00",
            categoryIds = new[] { garden }
        });
        var id = created.GetProperty("postId").GetInt32();
        var post = await assistant.GetAsync("get_post", new { postId = id });
        var all = await assistant.GetAsync("list_posts");
        var found = await assistant.GetAsync("list_posts", new { search = "Garden", categoryId = garden });
        var none = await assistant.GetAsync("list_posts", new { search = "Kitchen" });
        var categories = await assistant.GetAsync("list_categories");

        Assert.Equal($"https://localhost/ViewBlogPost/{id}", created.GetProperty("url").GetString());
        Assert.True(created.GetProperty("public").GetBoolean());
        Assert.False(created.TryGetProperty("note", out _));
        Assert.Equal("Garden news", post.GetProperty("title").GetString());
        Assert.Equal("<p>It opens in <b>May</b> &amp; June.</p>", post.GetProperty("contentHtml").GetString());
        Assert.Equal("<p>News</p>", post.GetProperty("summaryHtml").GetString());
        Assert.Equal("2026-05-04T09:30:00", post.GetProperty("date").GetString());
        Assert.Equal("admin", post.GetProperty("author").GetString());
        Assert.Equal([garden], post.GetProperty("categoryIds").EnumerateArray().Select(x => x.GetInt32()));
        Assert.Equal(created.GetProperty("version").GetString(), post.GetProperty("version").GetString());
        Assert.False(post.TryGetProperty("nextOffset", out _));
        Assert.False(Assert.Single(all.GetProperty("posts").EnumerateArray()).TryGetProperty("contentHtml", out _));
        Assert.Equal(1, found.GetProperty("total").GetInt32());
        Assert.Equal(0, none.GetProperty("total").GetInt32());
        Assert.Equal([1, 0], categories.GetProperty("categories").EnumerateArray().Select(x => x.GetProperty("postCount").GetInt32()));
    }

    [Fact]
    public async Task ANewsletter_CanBeCreatedReadChangedAndListed()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();

        var created = await assistant.GetAsync("create_newsletter", new
        {
            title = "May news",
            contentHtml = "<p>It opens in May.</p>",
            date = "2026-05-04T09:30:00"
        });
        var id = created.GetProperty("newsletterId").GetInt32();
        var version = created.GetProperty("version").GetString();
        var changed = await assistant.GetAsync("update_newsletter", new
        {
            newsletterId = id,
            version,
            contentEdits = new[] { new { oldText = "May", newText = "June" } }
        });
        var stale = await assistant.CallAsync("update_newsletter", new { newsletterId = id, version, title = "x" });
        var nothing = await assistant.CallAsync(
            "update_newsletter", new { newsletterId = id, version = changed.GetProperty("version").GetString() });
        var read = await assistant.GetAsync("get_newsletter", new { newsletterId = id });
        var list = await assistant.GetAsync("list_newsletters");
        var audit = await host.DbAsync(x => x.McpAuditLog.SingleAsync(y => y.Tool == "update_newsletter" && y.Outcome == "Ok"));

        Assert.Equal("stale", stale.Code);
        Assert.Equal("validation_failed", nothing.Code);
        Assert.Equal("May news", read.GetProperty("title").GetString());
        Assert.Equal("<p>It opens in June.</p>", read.GetProperty("contentHtml").GetString());
        Assert.Equal("2026-05-04T09:30:00", read.GetProperty("date").GetString());
        Assert.Equal(changed.GetProperty("version").GetString(), read.GetProperty("version").GetString());
        Assert.False(Assert.Single(list.GetProperty("newsletters").EnumerateArray()).TryGetProperty("contentHtml", out _));
        Assert.Contains("opens in May", audit.BeforeJson);
    }

    [Theory]
    [InlineData("News\nBcc: other@example.com", "<p>x</p>")]
    [InlineData(" ", "<p>x</p>")]
    [InlineData("News", Script)]
    public async Task ABadNewsletter_IsNotStored(string title, string contentHtml)
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();

        var reply = await assistant.CallAsync("create_newsletter", new { title, contentHtml });

        Assert.True(reply.IsError);
        Assert.Equal(0, await host.DbAsync(x => x.Newsletters.CountAsync()));
    }

    [Fact]
    public async Task APostWithoutOptionalValues_GetsTheTimeOfTheServerAndNoSummary()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();

        var created = await assistant.GetAsync("create_post", new { title = "T", contentHtml = "<p>x</p>" });
        var post = await host.DbAsync(x => x.Blogs.SingleAsync());

        Assert.InRange(post.BlogDate, host.Clock.GetLocalNow().DateTime.AddMinutes(-1), host.Clock.GetLocalNow().DateTime);
        Assert.Equal("", post.BlogSummary);
        Assert.Equal(post.BlogId, created.GetProperty("postId").GetInt32());
    }

    [Theory]
    [InlineData("2030-06-01T12:00:00", true)]
    [InlineData("2020-06-01T12:00:00Z", false)]
    [InlineData("2020-06-01T12:00:00+05:00", false)]
    public async Task ADate_IsTheLocalTimeOfTheServer(string date, bool future)
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();

        var created = await assistant.GetAsync("create_post", new { title = "T", contentHtml = "x", date });
        var stored = (await host.DbAsync(x => x.Blogs.SingleAsync())).BlogDate;

        var expected = date.Length == 19
            ? DateTime.Parse(date)
            : TimeZoneInfo.ConvertTime(DateTimeOffset.Parse(date), host.Clock.LocalTimeZone).DateTime;
        Assert.Equal(expected, stored);
        Assert.Equal(future, created.TryGetProperty("note", out _));
    }

    [Fact]
    public async Task AnUpdate_ChangesOnlyWhatIsSentAndKeepsTheOldText()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        var (id, version) = await CreatePostAsync(assistant, "<p>It opens in May.</p><p>Bye</p>");

        var updated = await assistant.GetAsync("update_post", new
        {
            postId = id,
            version,
            contentEdits = new[] { new { oldText = "in May", newText = "in June" }, new { oldText = "<p>Bye</p>", newText = "" } }
        });
        var post = await assistant.GetAsync("get_post", new { postId = id });
        var audit = await host.DbAsync(x => x.McpAuditLog.SingleAsync(y => y.Tool == "update_post"));

        Assert.NotEqual(version, updated.GetProperty("version").GetString());
        Assert.Equal(updated.GetProperty("version").GetString(), post.GetProperty("version").GetString());
        Assert.Equal("<p>It opens in June.</p>", post.GetProperty("contentHtml").GetString());
        Assert.Equal("Title", post.GetProperty("title").GetString());
        Assert.Equal("<p>Summary</p>", post.GetProperty("summaryHtml").GetString());
        Assert.Equal("Ok", audit.Outcome);
        Assert.Equal(id.ToString(), audit.TargetId);
        Assert.Contains("<p>It opens in May.</p>", audit.BeforeJson);
        Assert.Equal(2, await host.DbAsync(x => x.Logs.CountAsync()));
    }

    [Fact]
    public async Task Categories_AreReplacedByAnUpdate()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        await host.AddAsync(
            new Categorys { CategoryId = 1, Title = "A", Description = "" },
            new Categorys { CategoryId = 2, Title = "B", Description = "" },
            new Categorys { CategoryId = 3, Title = "C", Description = "" });
        var (id, version) = await CreatePostAsync(assistant, "x", [1, 2]);

        version = (await assistant.GetAsync("update_post", new { postId = id, version, categoryIds = new[] { 3, 2, 3 } })).GetProperty("version").GetString()!;
        var replaced = await GetCategoriesAsync();
        version = (await assistant.GetAsync("update_post", new { postId = id, version, title = "New" })).GetProperty("version").GetString()!;
        var kept = await GetCategoriesAsync();
        await assistant.GetAsync("update_post", new { postId = id, version, categoryIds = Array.Empty<int>() });

        Assert.Equal([2, 3], replaced);
        Assert.Equal([2, 3], kept);
        Assert.Empty(await GetCategoriesAsync());

        Task<List<int>> GetCategoriesAsync() =>
            host.DbAsync(x => x.BlogCategory.Where(y => y.BlogId == id).Select(y => y.CategoryId).Order().ToListAsync());
    }

    [Fact]
    public async Task AnOldVersion_IsStale()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        var (id, version) = await CreatePostAsync(assistant, "one");
        var current = (await assistant.GetAsync("update_post", new { postId = id, version, title = "First" })).GetProperty("version").GetString();

        var stale = await assistant.CallAsync("update_post", new { postId = id, version, title = "Second" });
        var missing = await assistant.CallAsync("update_post", new { postId = id, version = "", title = "Third" });

        Assert.Equal("stale", stale.Code);
        Assert.Equal(current, stale.Json.GetProperty("details").GetProperty("currentVersion").GetString());
        Assert.Equal("validation_failed", missing.Code);
        Assert.Equal("First", (await host.DbAsync(x => x.Blogs.SingleAsync())).BlogTitle);
    }

    [Fact]
    public async Task TwoUpdatesAtTheSameTime_OnlyOneIsSaved()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var first = await host.ConnectAsync();
        await using var second = await host.ConnectAsync();
        var (id, version) = await CreatePostAsync(first, "one");

        var replies = await Task.WhenAll(
            first.CallAsync("update_post", new { postId = id, version, title = "First" }),
            second.CallAsync("update_post", new { postId = id, version, title = "Second" }));

        Assert.Equal("stale", Assert.Single(replies, x => x.IsError).Code);
    }

    [Theory]
    [InlineData("nothing", "not found")]
    [InlineData("a", "more than once")]
    [InlineData("", "is empty")]
    public async Task AnEdit_MustMatchExactlyOnce(string oldText, string message)
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        var (id, version) = await CreatePostAsync(assistant, "a b a");

        var reply = await assistant.CallAsync("update_post", new { postId = id, version, contentEdits = new[] { new { oldText, newText = "x" } } });

        Assert.Equal("validation_failed", reply.Code);
        Assert.Contains(message, reply.Message);
        Assert.Equal("a b a", (await host.DbAsync(x => x.Blogs.SingleAsync())).BlogContent);
    }

    [Fact]
    public async Task WrongValues_ChangeNothing()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        var (id, version) = await CreatePostAsync(assistant, "one");

        object[] creates =
        [
            new { title = " ", contentHtml = "x" },
            new { title = new string('x', 501), contentHtml = "x" },
            new { title = "T", contentHtml = "x", categoryIds = new[] { 99 } },
            new { title = "T", contentHtml = "x", date = "tomorrow" },
            new { title = "T", contentHtml = "x", date = "0001-01-01T00:00:00" },
            new { title = "T", contentHtml = Script },
            new { title = "T", contentHtml = "x", summaryHtml = Script }
        ];
        object[] updates =
        [
            new { postId = id, version },
            new { postId = id, version, contentHtml = "x", contentEdits = new[] { new { oldText = "one", newText = "x" } } },
            new { postId = id, version, contentEdits = new[] { new { oldText = "one", newText = Script } } },
            new { postId = id, version, summaryHtml = Script },
            new { postId = id, version, categoryIds = new[] { 99 } }
        ];
        foreach (var arguments in creates)
            Assert.Equal("validation_failed", (await assistant.CallAsync("create_post", arguments)).Code);
        foreach (var arguments in updates)
            Assert.Equal("validation_failed", (await assistant.CallAsync("update_post", arguments)).Code);

        Assert.Equal("not_found", (await assistant.CallAsync("get_post", new { postId = 999 })).Code);
        Assert.Equal("not_found", (await assistant.CallAsync("update_post", new { postId = 999, version, title = "x" })).Code);
        Assert.Equal("validation_failed", (await assistant.CallAsync("list_posts", new { page = 0 })).Code);
        Assert.Equal(version, (await assistant.GetAsync("get_post", new { postId = id })).GetProperty("version").GetString());
        // Nothing was overwritten, so no old text was saved
        Assert.False(await host.DbAsync(x => x.McpAuditLog.AnyAsync(y => y.BeforeJson != null)));
    }

    [Fact]
    public async Task AnOldPostWithAScript_CanBeCorrectedButGetsNoSecondScript()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        await host.AddAsync(new Blogs { BlogId = 7, BlogTitle = "Old", BlogSummary = "", BlogContent = "<p>Helo</p>" + Script, BlogUserName = "jane@example.com", BlogDate = new DateTime(2020, 1, 1) });
        var post = await assistant.GetAsync("get_post", new { postId = 7 });
        var version = post.GetProperty("version").GetString();

        var refused = await assistant.CallAsync("update_post", new { postId = 7, version, contentHtml = "<p>Hello</p>" + Script + Script });
        await assistant.GetAsync("update_post", new { postId = 7, version, contentEdits = new[] { new { oldText = "Helo", newText = "Hello" } } });

        Assert.Equal("j***@e***.com", post.GetProperty("author").GetString());
        Assert.Contains("element <script>", refused.Json.GetProperty("details").GetProperty("problems")[0].GetString());
        Assert.Equal("<p>Hello</p>" + Script, (await host.DbAsync(x => x.Blogs.SingleAsync())).BlogContent);
    }

    [Theory]
    [InlineData("<p>0123456789</p>")]
    [InlineData("\U0001F600\U0001F601")]
    [InlineData("\"\r\n\\")]
    public async Task ALongPost_ComesInParts(string piece)
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        // An odd start, so that a part would end in the middle of an emoji
        var content = "x" + string.Concat(Enumerable.Repeat(piece, 100_000 / piece.Length + 1));
        await host.AddAsync(new Blogs { BlogId = 1, BlogTitle = "Long", BlogSummary = content, BlogContent = content, BlogUserName = "a", BlogDate = new DateTime(2020, 1, 1) });

        var text = new StringBuilder();
        int? offset = 0;
        while (offset is int start)
        {
            var part = await assistant.GetAsync("get_post", new { postId = 1, offset = start });
            Assert.Equal(content.Length, part.GetProperty("totalChars").GetInt32());
            Assert.InRange(part.GetProperty("contentHtml").GetString()!.Length, 1, 30_000);
            Assert.Equal(start == 0, part.TryGetProperty("summaryHtml", out _));
            text.Append(part.GetProperty("contentHtml").GetString());
            offset = part.TryGetProperty("nextOffset", out var next) ? next.GetInt32() : null;
        }

        Assert.Equal(content, text.ToString());
        Assert.Equal("validation_failed", (await assistant.CallAsync("get_post", new { postId = 1, offset = -1 })).Code);
        Assert.Equal("validation_failed", (await assistant.CallAsync("get_post", new { postId = 1, offset = content.Length + 1 })).Code);
    }

    [Fact]
    public async Task Lists_HavePagesAndShortTexts()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        await host.AddAsync(Enumerable.Range(1, 25).Select(x => (object)new Blogs
        {
            BlogId = x,
            BlogTitle = new string('t', 400),
            BlogSummary = "",
            BlogContent = "",
            BlogUserName = "a",
            BlogDate = new DateTime(2020, 1, x)
        }).ToArray());

        var first = await assistant.GetAsync("list_posts");
        var second = await assistant.GetAsync("list_posts", new { page = 2 });

        Assert.Equal(Enumerable.Range(6, 20).Reverse(), first.GetProperty("posts").EnumerateArray().Select(x => x.GetProperty("postId").GetInt32()));
        Assert.Equal(5, second.GetProperty("posts").GetArrayLength());
        Assert.Equal(25, second.GetProperty("total").GetInt32());
        Assert.Equal(203, first.GetProperty("posts")[0].GetProperty("title").GetString()!.Length);
    }

    [Fact]
    public async Task ACategory_CanBeUpdated()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        var created = await assistant.GetAsync("create_category", new { title = "Gardn", description = "Plants" });
        var id = created.GetProperty("categoryId").GetInt32();
        var version = created.GetProperty("version").GetString();

        var updated = await assistant.GetAsync("update_category", new { categoryId = id, version, title = "Garden" });
        var stale = await assistant.CallAsync("update_category", new { categoryId = id, version, title = "Gardens" });
        var empty = await assistant.CallAsync("update_category", new { categoryId = id, version = updated.GetProperty("version").GetString() });
        var unknown = await assistant.CallAsync("update_category", new { categoryId = 99, version, title = "x" });
        var tooLong = await assistant.CallAsync("create_category", new { title = "x", description = new string('x', 501) });

        Assert.Equal("Garden", updated.GetProperty("title").GetString());
        Assert.Equal("Plants", updated.GetProperty("description").GetString());
        Assert.Equal("stale", stale.Code);
        Assert.Equal("validation_failed", empty.Code);
        Assert.Equal("not_found", unknown.Code);
        Assert.Equal("validation_failed", tooLong.Code);
        Assert.Contains("Gardn", (await host.DbAsync(x => x.McpAuditLog.SingleAsync(y => y.BeforeJson != null))).BeforeJson);
    }

    [Theory]
    [InlineData("jane@example.com", "j***@e***.com")]
    [InlineData("a@b", "a***@b***")]
    [InlineData("jane", "jane")]
    [InlineData(null, null)]
    public void Addresses_AreHidden(string? address, string? expected) => Assert.Equal(expected, McpText.HideAddress(address));

    private static async Task<(int Id, string Version)> CreatePostAsync(TestAssistant assistant, string contentHtml, int[]? categoryIds = null)
    {
        var created = await assistant.GetAsync("create_post", new { title = "Title", summaryHtml = "<p>Summary</p>", contentHtml, categoryIds = categoryIds ?? [] });
        return (created.GetProperty("postId").GetInt32(), created.GetProperty("version").GetString()!);
    }
}
