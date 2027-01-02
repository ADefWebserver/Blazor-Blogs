using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using BlazorBlogs.Mcp;
using BlazorBlogs.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;

namespace BlazorBlogs.Tests;

public sealed class SettingsUpdateServiceTests
{
    [Fact]
    public async Task OnlySentFields_ChangeInOneSave()
    {
        await using var site = new SettingsSite();
        await site.SetAsync(("ApplicationName", "Old"), ("SMTPServer", "mail.example.com"), ("DisqusShortName", "blog"));

        await site.Service.ApplyAsync(
            new SiteSettingsPatch { ApplicationName = " New ", AllowRegistration = true, SmtpAuthentication = "ntlm" }, default);

        Assert.Equal(1, site.Saves);
        Assert.Equal(
            new Dictionary<string, string?>
            {
                ["ApplicationName"] = "New",
                ["SMTPServer"] = "mail.example.com",
                ["DisqusShortName"] = "blog",
                ["AllowRegistration"] = "True",
                ["SMTPAuthendication"] = "2"
            },
            await site.GetAllAsync());
    }

    [Fact]
    public async Task AnEmptyText_ClearsTheSetting()
    {
        await using var site = new SettingsSite();
        await site.SetAsync(("ApplicationLogo", "uploads/logo.png"));

        await site.Service.ApplyAsync(new SiteSettingsPatch { ApplicationLogo = "" }, default);

        Assert.Equal("", (await site.GetAllAsync())["ApplicationLogo"]);
    }

    [Fact]
    public async Task AChangeBySomebodyElse_IsNotKeptByAnOpenPage()
    {
        await using var site = new SettingsSite();
        await site.Service.ApplyAsync(new SiteSettingsPatch { ApplicationName = "Mine" }, default);
        await site.SetAsync(("ApplicationName", "Theirs"));

        await site.Service.ApplyAsync(new SiteSettingsPatch { ApplicationName = "Mine" }, default);

        Assert.Equal("Mine", (await site.GetAllAsync())["ApplicationName"]);
    }

    [Theory]
    [InlineData("mail.example.com:587", false)]
    [InlineData("MAIL.example.com", false)]
    [InlineData("mail.example.org", true)]
    [InlineData("other.example.com:25", true)]
    public async Task ANewMailHost_DeletesTheSavedPassword(string server, bool deletes)
    {
        await using var site = new SettingsSite();
        await site.SetAsync(("SMTPServer", "mail.example.com:25"), ("SMTPPassword", "saved"));
        var patch = new SiteSettingsPatch { SmtpServer = server };

        Assert.Equal(deletes, await site.Service.ClearsMailPasswordAsync(patch));
        await site.Service.ApplyAsync(patch, default);

        Assert.Equal(deletes ? "" : "saved", (await site.GetAllAsync())["SMTPPassword"]);
    }

    [Fact]
    public async Task ThePage_SavesTheServerTogetherWithItsPassword()
    {
        await using var site = new SettingsSite();
        await site.SetAsync(("SMTPServer", "mail.example.com"), ("SMTPPassword", "saved"));

        await site.Service.ApplyAsync(
            new SiteSettingsPatch { SmtpServer = "mail.example.org", SmtpPassword = "new" }, default);

        Assert.Equal("new", (await site.GetAllAsync())["SMTPPassword"]);
    }

    [Theory]
    [InlineData(null, "Raw")]
    [InlineData("Rich", "Rich")]
    public async Task ANewHeader_SetsTheEditor(string? mode, string expected)
    {
        await using var site = new SettingsSite();

        await site.Service.ApplyAsync(
            new SiteSettingsPatch { ApplicationHeaderHtml = "<p>Hi</p>", ApplicationHeaderEditorMode = mode }, default);

        Assert.Equal(expected, (await site.GetAllAsync())["ApplicationHeaderEditorMode"]);
    }

    public static TheoryData<string, string, bool> Values => new()
    {
        { "applicationName", "My blog", true },
        { "applicationName", " ", false },
        { "applicationName", "a\nb", false },
        { "applicationName", new string('a', 200), true },
        { "applicationName", new string('a', 201), false },
        { "applicationLogo", "", true },
        { "applicationLogo", "uploads/logo.png", true },
        { "applicationLogo", "https://example.com/logo.png", true },
        { "applicationLogo", "http://example.com/logo.png", false },
        { "applicationLogo", "uploads/none.png", false },
        { "applicationLogo", "uploads/trip", false },
        { "applicationLogo", "uploads/../appsettings.json", false },
        { "applicationLogo", "javascript:alert(1)", false },
        { "applicationHeaderHtml", "<h1>Hi</h1>", true },
        { "applicationHeaderHtml", "<script>stored()</script>", true },
        { "applicationHeaderHtml", "<script>new()</script>", false },
        { "applicationHeaderHtml", "<h1 onclick=\"x()\">Hi</h1>", false },
        { "applicationHeaderHtml", "<p>" + new string('a', 4000) + "</p>", false },
        { "siteBaseUrl", "", true },
        { "siteBaseUrl", "https://blog.example.com", true },
        { "siteBaseUrl", "http://localhost:5000/blog", true },
        { "siteBaseUrl", "blog.example.com", false },
        { "siteBaseUrl", "ftp://example.com", false },
        { "themeAccentColor", "#0f766E", true },
        { "themeAccentColor", "#0f766", false },
        { "themeAccentColor", "#0f766e;}", false },
        { "themeAccentColor", "red", false },
        { "themeAccentColor", "#0f766e\n", false },
        { "disqusShortName", "my-blog", true },
        { "disqusShortName", "", true },
        { "disqusShortName", "evil.example.com/", false },
        { "disqusShortName", new string('a', 61), false },
        { "googleTrackingId", "G-ABC123", true },
        { "googleTrackingId", "');alert(1);('", false },
        { "googleTrackingId", new string('a', 41), false },
        { "smtpServer", "mail.example.com", true },
        { "smtpServer", "mail.example.com:587", true },
        { "smtpServer", "192.0.2.1:25", true },
        { "smtpServer", "", false },
        { "smtpServer", "mail.example.com:", false },
        { "smtpServer", "mail.example.com:0", false },
        { "smtpServer", "mail.example.com:65536", false },
        { "smtpServer", "mail.example.com:25:25", false },
        { "smtpServer", "https://mail.example.com", false },
        { "smtpAuthentication", "Basic", true },
        { "smtpAuthentication", "anonymous", true },
        { "smtpAuthentication", "1", false },
        { "smtpAuthentication", "OAuth", false },
        { "smtpUserName", "site", true },
        { "smtpUserName", "", true },
        { "smtpUserName", new string('a', 4001), false },
        { "smtpFromEmail", "site@example.com", true },
        { "smtpFromEmail", "", false },
        { "smtpFromEmail", "Site <site@example.com>", false },
        { "smtpFromEmail", "a@example.com, b@example.com", false }
    };

    [Theory]
    [MemberData(nameof(Values))]
    public async Task EachValue_IsChecked(string name, string value, bool valid)
    {
        await using var site = new SettingsSite();
        await site.SetAsync(("ApplicationHeader", "<script>stored()</script>"));
        site.Media.CreateFolder("", "trip");
        await site.Media.SaveImageAsync(new MemoryStream(TestFiles.Png), "logo.png", "", default);
        var patch = McpJson.Deserialize<SiteSettingsPatch>(McpJson.Serialize(new Dictionary<string, string> { [name] = value }));

        var problems = await site.Service.ValidateAsync(patch, default);

        if (valid)
            Assert.Empty(problems);
        else
            Assert.All(problems.DefaultIfEmpty(), x => Assert.Equal(name, x!.Name));
    }

    [Fact]
    public void WebsiteOnlyValues_AreNeverPartOfARequest()
    {
        var json = McpJson.Serialize(new SiteSettingsPatch { SmtpPassword = "x", ApplicationHeaderEditorMode = "Rich" });
        var read = McpJson.Deserialize<SiteSettingsPatch>("""{"smtpPassword":"x","applicationHeaderEditorMode":"Rich"}""");

        Assert.Equal("{}", json);
        Assert.Null(read.SmtpPassword);
        Assert.Null(read.ApplicationHeaderEditorMode);
    }

    private sealed class SettingsSite : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "blazorblogs-tests", Guid.NewGuid().ToString("N"));
        private readonly string _database = Guid.NewGuid().ToString("N");
        private readonly SaveCounter _counter = new();
        private readonly BlazorBlogsContext _context;

        public SettingsSite()
        {
            _context = Create(_counter);
            Media = new MediaLibraryService(TestPaths.Create(_root), _context);
            Service = new SettingsUpdateService(
                _context, new GeneralSettingsService(_context), new HtmlContentGuard(new FixedOptions()), Media);
        }

        public MediaLibraryService Media { get; }
        public SettingsUpdateService Service { get; }
        public int Saves => _counter.Count;

        public async Task SetAsync(params (string Name, string Value)[] values)
        {
            await using var context = Create();
            foreach (var (name, value) in values)
                await new GeneralSettingsService(context).SetSettingAsync(name, value);
        }

        public async Task<Dictionary<string, string?>> GetAllAsync()
        {
            await using var context = Create();
            return await context.Settings.ToDictionaryAsync(x => x.SettingName, x => (string?)x.SettingValue);
        }

        private BlazorBlogsContext Create(params IInterceptor[] interceptors) =>
            new(new DbContextOptionsBuilder<BlazorBlogsContext>()
                .UseInMemoryDatabase(_database)
                .AddInterceptors(interceptors)
                .Options);

        public async ValueTask DisposeAsync()
        {
            await _context.DisposeAsync();
            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }
    }

    private sealed class SaveCounter : SaveChangesInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }

    private sealed class FixedOptions : IOptionsMonitor<McpOptions>
    {
        public McpOptions CurrentValue { get; } = new();
        public McpOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<McpOptions, string?> listener) => null;
    }
}
