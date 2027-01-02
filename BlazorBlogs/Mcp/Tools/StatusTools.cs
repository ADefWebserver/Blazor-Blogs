using System.ComponentModel;
using BlazorBlogs.Data;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;

namespace BlazorBlogs.Mcp.Tools;

[McpServerToolType]
public sealed class StatusTools(
    McpCallerAccessor callers,
    BlazorBlogsContext context,
    GeneralSettingsService settingsService,
    StripeSettingsService stripeSettings,
    GoogleAuthSettingsService googleSettings,
    TimeProvider time)
{
    [McpServerTool(Name = "get_site_status", Title = "Get site status", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read)]
    [Description("The version, the time of the server, which functions are on, what is configured, how many records there are, and how many of your requests wait for approval. Call this first.")]
    public async Task<object> GetSiteStatus(CancellationToken ct)
    {
        var caller = await callers.GetAsync();
        var settings = await settingsService.GetGeneralSettingsAsync();
        var stripe = await stripeSettings.GetAsync();
        var google = await googleSettings.GetAsync();
        var now = time.GetUtcNow();

        return new
        {
            applicationName = settings.ApplicationName,
            version = AppSchema.CurrentVersion,
            siteUrl = caller.BaseUrl,
            access = caller.Access.ToString(),
            serverTime = time.GetLocalNow().ToString("yyyy-MM-dd'T'HH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture),
            serverTimeZone = time.LocalTimeZone.Id,
            switches = new
            {
                newsletter = settings.NewsletterEnabled,
                registration = settings.AllowRegistration,
                disqus = bool.TryParse(settings.DisqusEnabled, out var disqus) && disqus,
                googleSiteSearch = settings.GoogleSiteSearchEnabled,
                googleSignIn = google.Enabled,
                payments = stripe.Enabled
            },
            configured = new
            {
                siteBaseUrl = !string.IsNullOrWhiteSpace(settings.SiteBaseUrl),
                email = !string.IsNullOrWhiteSpace(settings.SMTPServer) && !string.IsNullOrWhiteSpace(settings.SMTPFromEmail),
                googleSignIn = !string.IsNullOrWhiteSpace(google.ClientId) && !string.IsNullOrWhiteSpace(google.ClientSecret),
                payments = stripe.IsConfigured
            },
            counts = new
            {
                posts = await context.Blogs.CountAsync(ct),
                categories = await context.Categorys.CountAsync(ct),
                newsletters = await context.Newsletters.CountAsync(ct),
                downloads = await context.Files.CountAsync(ct),
                users = await context.AspNetUsers.CountAsync(ct),
                themes = await context.ThemePackages.CountAsync(ct)
            },
            waitingRequests = await context.McpRequests.CountAsync(
                x => x.RequestedByUserId == caller.UserId
                    && x.Status == McpStatus.Waiting
                    && x.ExpiresUtc > now.UtcDateTime,
                ct)
        };
    }
}
