using System.ComponentModel;
using BlazorBlogs.Data;
using BlazorBlogs.Mcp.Requests;
using ModelContextProtocol.Server;

namespace BlazorBlogs.Mcp.Tools;

[McpServerToolType]
public sealed class SettingsTools(
    GeneralSettingsService settingsService,
    GoogleAuthSettingsService googleSettings,
    StripeSettingsService stripeSettings,
    IStripeGateway stripe,
    McpRequestSender requests)
{
    private const string ReasonText = "Why, in 1 to 500 characters. The administrator sees it.";

    [McpServerTool(Name = "get_settings", Title = "Get the settings", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read)]
    [Description("Returns the settings of the site, its emails, Google sign-in and payments. Passwords and keys are only \"set\" or \"not set\".")]
    public async Task<object> GetSettings()
    {
        var settings = await settingsService.GetGeneralSettingsAsync();
        var google = await googleSettings.GetAsync();
        var payments = await stripeSettings.GetAsync();
        return new
        {
            site = new
            {
                applicationName = settings.ApplicationName,
                applicationLogo = settings.ApplicationLogo,
                applicationHeaderHtml = settings.ApplicationHeader,
                applicationHeaderEnabled = settings.ApplicationHeaderEnabled,
                siteBaseUrl = settings.SiteBaseUrl,
                themeAccentColor = settings.ThemeAccentColor,
                googleSiteSearchEnabled = settings.GoogleSiteSearchEnabled,
                newsletterEnabled = settings.NewsletterEnabled,
                allowRegistration = settings.AllowRegistration,
                verifiedRegistration = settings.VerifiedRegistration,
                disqusEnabled = bool.TryParse(settings.DisqusEnabled, out var disqus) && disqus,
                disqusShortName = settings.DisqusShortName,
                googleTrackingId = settings.GoogleTrackingID
            },
            email = new
            {
                smtpServer = settings.SMTPServer,
                smtpAuthentication = SettingsUpdateService.GetAuthenticationName(settings.SMTPAuthendication),
                smtpSecure = settings.SMTPSecure,
                smtpUserName = settings.SMTPUserName,
                smtpFromEmail = settings.SMTPFromEmail,
                smtpPasswordState = GetState(settings.SMTPPassword)
            },
            googleSignIn = new
            {
                enabled = google.Enabled,
                clientId = google.ClientId,
                googleClientSecretState = GetState(google.ClientSecret)
            },
            payments = new
            {
                enabled = payments.Enabled,
                currency = payments.Currency,
                automaticTax = payments.AutomaticTax,
                taxBehavior = payments.TaxBehavior,
                taxCode = payments.TaxCode,
                guestLinkDays = payments.GuestLinkDays,
                guestMaxDownloads = payments.GuestMaxDownloads,
                stripeSecretKeyState = GetState(payments.SecretKey),
                stripeWebhookSecretState = GetState(payments.WebhookSecret)
            }
        };
    }

    [McpServerTool(Name = "request_update_site_settings", Title = "Ask to change site settings", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator to change settings of the site or its emails. Send only what changes. Changes nothing until the request is approved on the website. Passwords are entered on the Settings page.")]
    public Task<object> RequestUpdateSiteSettings(
        [Description(ReasonText)] string reason,
        [Description("The name of the site, 1 to 200 characters.")] string applicationName = null,
        [Description("The logo: an https address or a path from list_media. Empty removes it.")] string applicationLogo = null,
        [Description("The header of every page as HTML, up to 4,000 characters, without scripts and styles. Empty removes it.")] string applicationHeaderHtml = null,
        [Description("Whether the header is shown.")] bool? applicationHeaderEnabled = null,
        [Description("The public address of the site, for example https://blog.example.com. Links in emails use it.")] string siteBaseUrl = null,
        [Description("The accent color, for example #0f766e.")] string themeAccentColor = null,
        [Description("Whether the search box uses Google.")] bool? googleSiteSearchEnabled = null,
        [Description("Whether visitors can subscribe, and newsletters can be sent.")] bool? newsletterEnabled = null,
        [Description("Whether visitors can create an account.")] bool? allowRegistration = null,
        [Description("Whether a new account needs a confirmed address.")] bool? verifiedRegistration = null,
        [Description("Whether posts have Disqus comments.")] bool? disqusEnabled = null,
        [Description("The short name of the site at Disqus.")] string disqusShortName = null,
        [Description("The Google Analytics ID, for example G-XXXXXXX. Empty turns it off.")] string googleTrackingId = null,
        [Description("The mail server: host or host:port. A new host deletes the saved password.")] string smtpServer = null,
        [Description("How to sign in to the mail server: Anonymous, Basic or NTLM.")] string smtpAuthentication = null,
        [Description("Whether the connection to the mail server is encrypted.")] bool? smtpSecure = null,
        [Description("The user name at the mail server.")] string smtpUserName = null,
        [Description("The sender address of all emails.")] string smtpFromEmail = null,
        CancellationToken ct = default) =>
        requests.AskAsync(
            "update_site_settings",
            new SiteSettingsPatch
            {
                ApplicationName = applicationName,
                ApplicationLogo = applicationLogo,
                ApplicationHeaderHtml = applicationHeaderHtml,
                ApplicationHeaderEnabled = applicationHeaderEnabled,
                SiteBaseUrl = siteBaseUrl,
                ThemeAccentColor = themeAccentColor,
                GoogleSiteSearchEnabled = googleSiteSearchEnabled,
                NewsletterEnabled = newsletterEnabled,
                AllowRegistration = allowRegistration,
                VerifiedRegistration = verifiedRegistration,
                DisqusEnabled = disqusEnabled,
                DisqusShortName = disqusShortName,
                GoogleTrackingId = googleTrackingId,
                SmtpServer = smtpServer,
                SmtpAuthentication = smtpAuthentication,
                SmtpSecure = smtpSecure,
                SmtpUserName = smtpUserName,
                SmtpFromEmail = smtpFromEmail
            },
            reason,
            ct);

    [McpServerTool(Name = "request_test_email", Title = "Ask to send a test email", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator to send one test email to the sender address of the site. Sends nothing until the request is approved on the website.")]
    public Task<object> RequestTestEmail(
        [Description(ReasonText)] string reason,
        CancellationToken ct = default) =>
        requests.AskAsync("test_email", new { }, reason, ct);

    [McpServerTool(Name = "request_update_google_signin", Title = "Ask to change Google sign-in", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator to turn sign-in with Google on or off, or to change its client ID. Changes nothing until the request is approved on the website. The secret is entered on the Settings page.")]
    public Task<object> RequestUpdateGoogleSignIn(
        [Description(ReasonText)] string reason,
        [Description("Whether people can sign in with Google.")] bool? enabled = null,
        [Description("The client ID from the Google console.")] string clientId = null,
        CancellationToken ct = default) =>
        requests.AskAsync("update_google_signin", new { enabled, clientId }, reason, ct);

    [McpServerTool(Name = "request_update_payments", Title = "Ask to change payment settings", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator to change how downloads are paid with Stripe. Send only what changes. Changes nothing until the request is approved on the website. Keys are entered on the Settings page.")]
    public Task<object> RequestUpdatePayments(
        [Description(ReasonText)] string reason,
        [Description("Whether visitors can pay.")] bool? enabled = null,
        [Description("The currency of all prices, for example usd or eur.")] string currency = null,
        [Description("Whether Stripe calculates the tax.")] bool? automaticTax = null,
        [Description("inclusive if the prices contain the tax, or exclusive.")] string taxBehavior = null,
        [Description("The tax code of the downloads at Stripe, for example txcd_10000000. Empty uses the default of the account.")] string taxCode = null,
        [Description("How many days the link of a buyer without an account works, 1 to 365.")] int? guestLinkDays = null,
        [Description("How often that link works, 1 to 100.")] int? guestMaxDownloads = null,
        CancellationToken ct = default) =>
        requests.AskAsync(
            "update_payments",
            new { enabled, currency, automaticTax, taxBehavior, taxCode, guestLinkDays, guestMaxDownloads },
            reason,
            ct);

    [McpServerTool(Name = "test_stripe_connection", Title = "Test the connection to Stripe", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read)]
    [Description("Checks whether the saved Stripe key works and whether Stripe Tax is active. Changes nothing.")]
    public async Task<object> TestStripeConnection(CancellationToken ct = default)
    {
        var settings = await stripeSettings.GetAsync();
        if (string.IsNullOrWhiteSpace(settings.SecretKey))
            throw new McpToolException(
                McpErrors.NotConfigured,
                "The key of Stripe is not set. An administrator enters it on the Settings page.",
                new { missing = new[] { "stripeSecretKey" } });

        var result = await stripe.TestConnectionAsync(settings, ct);
        return new
        {
            connected = result.Connected,
            taxActive = result.TaxActive,
            // The message of Stripe may show a part of the key
            message = result.Connected
                ? result.Message
                : "Stripe did not accept the key, or cannot be reached. The button on the Settings page shows the reason."
        };
    }

    private static string GetState(string secret) => string.IsNullOrWhiteSpace(secret) ? "not set" : "set";
}
