using System.Text.RegularExpressions;
using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace BlazorBlogs.Tests;

public sealed class SettingsPageAndNewsletterToggleTests
{
    // Services whose constructors take the scoped BlazorBlogsContext (directly or through
    // GeneralSettingsService). A panel that @injects one of these shares the circuit's
    // single DbContext with every other panel on the Settings page, and their
    // OnInitializedAsync queries can overlap ("A second operation was started on this
    // context instance"), which terminates the circuit.
    private static readonly string[] ContextBackedServices =
    [
        "GeneralSettingsService",
        "SiteUrlService",
        "IThemePackageService",
        "StripeSettingsService",
        "GoogleAuthSettingsService",
        "BlogsService",
        "EmailService"
    ];

    [Theory]
    [InlineData("Components", "ThemeManager.razor")]
    [InlineData("Components", "StripeSettingsPanel.razor")]
    [InlineData("Components", "Pages", "GoogleAuthSettingsPanel.razor")]
    public void SettingsPanels_UseTheirOwnScopeForDatabaseServices(params string[] path)
    {
        var source = ReadSource(path);

        Assert.Contains("@inherits OwningComponentBase", source, StringComparison.Ordinal);
        foreach (var service in ContextBackedServices)
        {
            Assert.DoesNotMatch(
                new Regex($@"^@inject\s+{Regex.Escape(service)}\b", RegexOptions.Multiline),
                source);
        }
    }

    [Fact]
    public void SettingsPage_RendersOnlyTheScopedPanels()
    {
        var settings = ReadSource("Components", "Pages", "Settings.razor");
        var panels = Regex.Matches(settings, @"<(\w+(?:Manager|Panel))\s*/>")
            .Select(match => match.Groups[1].Value)
            .OrderBy(name => name)
            .ToArray();

        // A new panel must be added to SettingsPanels_UseTheirOwnScopeForDatabaseServices.
        Assert.Equal(["GoogleAuthSettingsPanel", "StripeSettingsPanel", "ThemeManager"], panels);
    }

    [Fact]
    public async Task NewsletterEnabled_DefaultsToTrueWhenMissingAndCanBeTurnedOff()
    {
        var options = new DbContextOptionsBuilder<BlazorBlogsContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        await using var context = new BlazorBlogsContext(options);
        var settingsService = new GeneralSettingsService(context);

        Assert.True(new GeneralSettings().NewsletterEnabled);
        Assert.True((await settingsService.GetGeneralSettingsAsync()).NewsletterEnabled);

        await settingsService.SetSettingAsync("NewsletterEnabled", "False");
        Assert.False((await settingsService.GetGeneralSettingsAsync()).NewsletterEnabled);

        await settingsService.SetSettingAsync("NewsletterEnabled", "True");
        Assert.True((await settingsService.GetGeneralSettingsAsync()).NewsletterEnabled);
    }

    [Fact]
    public void NewsletterDisabled_HidesEveryPublicEntryPoint()
    {
        Assert.Contains("@if (NewsletterEnabled)", ReadSource("Components", "Layout", "TopBar.razor"));
        Assert.Contains("NewsletterEnabled=\"@objGeneralSettings.NewsletterEnabled\"",
            ReadSource("Components", "Layout", "MainLayout.razor"));
        Assert.Contains("@if (NewsletterEnabled)", ReadSource("Components", "Pages", "Index.razor"));
        Assert.Contains("@if (GeneralSettingsState.Current.NewsletterEnabled)",
            ReadSource("Components", "Pages", "ViewBlogPost.razor"));
        Assert.Contains("@if (GeneralSettingsState.Current.NewsletterEnabled)",
            ReadSource("Components", "Account", "Shared", "ManageNavMenu.razor"));

        var register = ReadSource("Components", "Account", "Pages", "Register.razor");
        Assert.Contains("@if (newsletterEnabled)", register);
        Assert.Contains(".NewsletterEnabled;", register);
    }

    [Fact]
    public void NewsletterDisabled_StillAllowsUnsubscribeAndBlocksSending()
    {
        var account = ReadSource("Components", "Account", "Pages", "Manage", "Newsletter.razor");
        Assert.Contains("Action == \"toggle\" && (newsletterEnabled || user.NewsletterSubscriber)", account);

        var preferences = ReadSource("Components", "Pages", "Newsletter", "NewsletterPreferences.razor");
        Assert.Contains("Action == \"unsubscribe\" || (Action == \"subscribe\" && newsletterEnabled)", preferences);

        var campaign = ReadSource("Components", "Pages", "Newsletter", "NewsletterCampainEdit.razor");
        var lease = campaign.IndexOf("SendRegistry.TryBegin(", StringComparison.Ordinal);
        var guard = campaign.IndexOf("!settings.NewsletterEnabled", StringComparison.Ordinal);
        var send = campaign.IndexOf("CampaignSender.SendAsync(", StringComparison.Ordinal);
        var start = campaign.IndexOf("private async Task ProcessCampaignAsync()", StringComparison.Ordinal);
        var firstAwait = campaign.IndexOf("await ", start, StringComparison.Ordinal);
        Assert.Contains("if (Sending || Lease is not null || SelectedNewslettersCampain is null)", campaign);
        Assert.True(lease > start && lease < firstAwait,
            "The send lease must be taken before the first await so double clicks cannot overlap.");
        Assert.True(guard > lease && guard < send, "The newsletter check must run before campaigns are sent.");
    }

    [Fact]
    public void SettingsPage_SavesTheNewsletterSetting()
    {
        var settings = ReadSource("Components", "Pages", "Settings.razor");
        Assert.Contains("id=\"newsletter-enabled\"", settings);
        Assert.Contains("NewsletterEnabled = objGeneralSettings.NewsletterEnabled,", settings);
        Assert.Contains("\"NewsletterEnabled\",", ReadSource("Data", "SettingsUpdateService.cs"));
    }

    private static string ReadSource(params string[] path) =>
        File.ReadAllText(Path.Combine([FindRepositoryRoot(), "BlazorBlogs", .. path]));

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BlazorBlogs.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Could not locate the repository root.");
    }
}
