using System.Text.RegularExpressions;
using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;

namespace BlazorBlogs.Mcp.Requests.Actions;

public sealed class UpdateSiteSettingsAction(
    SettingsUpdateService settings,
    BlazorBlogsContext database,
    McpAuditDetails details)
    : McpRequestAction<SiteSettingsPatch>
{
    protected override async Task<RequestPreview> PreviewAsync(SiteSettingsPatch arguments, CancellationToken ct)
    {
        var changes = await settings.GetChangesAsync(arguments);
        if (changes.Count == 0)
            throw new McpToolException(McpErrors.ValidationFailed, "Send at least one setting.");

        var problems = await settings.ValidateAsync(arguments, ct);
        if (problems.Count > 0)
            throw new McpToolException(
                McpErrors.ValidationFailed,
                string.Join(" ", problems.Select(x => x.Message)),
                new { fields = problems.Select(x => x.Name).Distinct() });

        return new RequestPreview(
            McpText.Cut($"Change the site settings: {string.Join(", ", changes.Select(x => x.Label))}", 400),
            null,
            changes.Select(x => new RequestChange(x.Label, x.Before, x.After)).ToList(),
            await GetWarningsAsync(arguments),
            GetState(changes));
    }

    protected override async Task<RequestOutcome> RunAsync(SiteSettingsPatch arguments, RequestRunContext context, CancellationToken ct)
    {
        details.Summary = "Change the site settings";
        var (changes, clearsPassword) = await database.RunInOneStepAsync(
            async () =>
            {
                var old = await settings.GetChangesAsync(arguments);
                context.CheckState(GetState(old));
                var clears = await settings.ClearsMailPasswordAsync(arguments);
                await settings.ApplyAsync(arguments, ct);
                return (old, clears);
            },
            ct);
        details.Summary = $"Change the site settings: {string.Join(", ", changes.Select(x => x.Name))}";
        details.Before = changes.ToDictionary(x => x.Name, x => x.Before);
        return new RequestOutcome(new
        {
            changed = changes.Select(x => x.Name),
            smtpPasswordState = clearsPassword ? "not set" : null
        });
    }

    private static string GetState(IReadOnlyList<SettingChange> changes) =>
        RequestPreview.HashOf(changes.Select(x => new { x.Name, x.Before }));

    private async Task<IReadOnlyList<string>> GetWarningsAsync(SiteSettingsPatch patch)
    {
        var warnings = new List<string>();
        if (await settings.ClearsMailPasswordAsync(patch))
            warnings.Add("The saved password of the mail server is deleted. Enter the one of the new server on the Settings page.");
        if (patch.SmtpSecure == false)
            warnings.Add("Emails and the password of the mail server are sent without encryption.");
        if (patch.SiteBaseUrl is not null)
            warnings.Add("The links in all emails start with the site address. Check that it is yours.");
        return warnings;
    }
}

public sealed class TestEmailAction(
    GeneralSettingsService settingsService,
    EmailService emails,
    McpAuditDetails details)
    : McpRequestAction<TestEmailAction.Arguments>
{
    public sealed record Arguments;

    protected override async Task<RequestPreview> PreviewAsync(Arguments arguments, CancellationToken ct)
    {
        var settings = await settingsService.GetGeneralSettingsAsync();
        EmailRequirements.CheckMailServer(settings);
        return new RequestPreview(
            "Send a test email",
            null,
            [
                new("Mail server", settings.SMTPServer, null),
                new("Recipient", settings.SMTPFromEmail, null)
            ],
            ["One email is sent to the sender address of this site."],
            RequestPreview.HashOf(settings.SMTPServer, settings.SMTPFromEmail));
    }

    protected override async Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext context, CancellationToken ct)
    {
        details.Summary = "Send a test email";
        var settings = await settingsService.GetGeneralSettingsAsync();
        var error = await emails.SendMailAsync(
            false,
            settings.SMTPFromEmail,
            "Blazor-Blogs Administrator",
            "", "",
            settings.SMTPFromEmail,
            "Blazor-Blogs SMTP Test Email",
            $"This is a Blazor-Blogs SMTP Test Email from: {context.BaseUrl}");
        return string.IsNullOrEmpty(error)
            ? new RequestOutcome(new { emailsSent = 1 })
            : throw new McpToolException(McpErrors.Unavailable, $"The email could not be sent. {error}");
    }
}

public sealed partial class UpdateGoogleSignInAction(
    GoogleAuthSettingsService google,
    ExternalAuthOptionsStore options,
    BlazorBlogsContext database,
    McpAuditDetails details)
    : McpRequestAction<UpdateGoogleSignInAction.Arguments>
{
    public sealed record Arguments(bool? Enabled, string ClientId);

    protected override async Task<RequestPreview> PreviewAsync(Arguments arguments, CancellationToken ct)
    {
        if (arguments is { Enabled: null, ClientId: null })
            throw ContentAdministrationService.Invalid("Send enabled or clientId.", "enabled");
        if (arguments.ClientId is not null && !ClientIdPattern().IsMatch(arguments.ClientId))
            throw ContentAdministrationService.Invalid("clientId can have up to 200 letters, digits, dots, hyphens and underscores.", "clientId");

        var old = await google.GetAsync();
        var next = Merge(old, arguments);
        if (next.Enabled)
        {
            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(next.ClientId))
                missing.Add("clientId");
            if (string.IsNullOrWhiteSpace(old.ClientSecret))
                missing.Add("googleClientSecret");
            if (missing.Count > 0)
                throw new McpToolException(
                    McpErrors.NotConfigured,
                    "Google sign-in needs a client ID and a client secret. An administrator enters the secret on the Settings page.",
                    new { missing });
        }

        var changes = new List<RequestChange>();
        if (arguments.Enabled is not null)
            changes.Add(new("Google sign-in", old.Enabled.ToString(), next.Enabled.ToString()));
        if (arguments.ClientId is not null)
            changes.Add(new("Client ID", old.ClientId, next.ClientId));
        return new RequestPreview(
            arguments.Enabled switch
            {
                true => "Turn Google sign-in on",
                false => "Turn Google sign-in off",
                _ => "Change the client ID of Google sign-in"
            },
            null,
            changes,
            old.Enabled && !next.Enabled
                ? ["People who have no password here cannot sign in until they set one with \"Forgot your password?\"."]
                : [],
            GetState(old));
    }

    protected override async Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext context, CancellationToken ct)
    {
        details.Summary = "Change the Google sign-in settings";
        var before = await database.RunInOneStepAsync(
            async () =>
            {
                var old = await google.GetAsync();
                context.CheckState(GetState(old));
                await google.SaveAsync(Merge(old, arguments));
                return old;
            },
            ct);
        details.Before = new { before.Enabled, before.ClientId };

        // The sign-in page reads this store, so a restart is not needed
        var saved = await google.GetAsync();
        options.UpdateGoogle(saved);
        return new RequestOutcome(new { enabled = saved.Enabled, clientId = saved.ClientId });
    }

    private static string GetState(GoogleAuthSettings settings) =>
        RequestPreview.HashOf(settings.Enabled, settings.ClientId, !string.IsNullOrWhiteSpace(settings.ClientSecret));

    // Without the secret: an empty one keeps the saved one
    private static GoogleAuthSettings Merge(GoogleAuthSettings old, Arguments arguments) => new()
    {
        Enabled = arguments.Enabled ?? old.Enabled,
        ClientId = arguments.ClientId ?? old.ClientId
    };

    [GeneratedRegex(@"^[A-Za-z0-9._-]{0,200}\z")]
    private static partial Regex ClientIdPattern();
}

public sealed partial class UpdatePaymentsAction(
    StripeSettingsService stripe,
    BlazorBlogsContext database,
    McpAuditDetails details)
    : McpRequestAction<UpdatePaymentsAction.Arguments>
{
    public sealed record Arguments(
        bool? Enabled,
        string Currency,
        bool? AutomaticTax,
        string TaxBehavior,
        string TaxCode,
        int? GuestLinkDays,
        int? GuestMaxDownloads);

    protected override async Task<RequestPreview> PreviewAsync(Arguments arguments, CancellationToken ct)
    {
        var old = await stripe.GetAsync();
        var next = Merge(await stripe.GetAsync(), arguments);

        var changes = new List<RequestChange>();
        void Add(object argument, string label, object before, object after)
        {
            if (argument is not null)
                changes.Add(new(label, before?.ToString(), after?.ToString()));
        }

        Add(arguments.Enabled, "Payments", old.Enabled, next.Enabled);
        Add(arguments.Currency, "Currency", old.Currency, next.Currency);
        Add(arguments.AutomaticTax, "Stripe calculates tax", old.AutomaticTax, next.AutomaticTax);
        Add(arguments.TaxBehavior, "Tax in the price", old.TaxBehavior, next.TaxBehavior);
        Add(arguments.TaxCode, "Tax code", old.TaxCode, next.TaxCode);
        Add(arguments.GuestLinkDays, "Days that a link for a guest works", old.GuestLinkDays, next.GuestLinkDays);
        Add(arguments.GuestMaxDownloads, "Downloads with a link for a guest", old.GuestMaxDownloads, next.GuestMaxDownloads);
        if (changes.Count == 0)
            throw new McpToolException(McpErrors.ValidationFailed, "Send at least one setting.");

        if (StripeSettingsService.FindProblem(next) is string problem)
            throw new McpToolException(McpErrors.ValidationFailed, problem);
        if (!TaxCodePattern().IsMatch(next.TaxCode))
            throw ContentAdministrationService.Invalid("taxCode must be empty or look like txcd_10000000.", "taxCode");
        if (arguments.Enabled == true && !old.IsConfigured)
            throw new McpToolException(
                McpErrors.NotConfigured,
                "Payments need the keys of Stripe. An administrator enters them on the Settings page.",
                new
                {
                    missing = new[]
                    {
                        string.IsNullOrWhiteSpace(old.SecretKey) ? "stripeSecretKey" : null,
                        string.IsNullOrWhiteSpace(old.WebhookSecret) ? "stripeWebhookSecret" : null
                    }.Where(x => x is not null)
                });

        var warnings = new List<string>();
        if (next.Enabled && !old.Enabled)
            warnings.Add("Visitors can pay for downloads from then on.");
        if (next.Currency != old.Currency)
            warnings.Add("The numbers of all prices stay the same, in the new currency.");
        return new RequestPreview(
            McpText.Cut($"Change the payment settings: {string.Join(", ", changes.Select(x => x.Label))}", 400),
            null,
            changes,
            warnings,
            GetState(old));
    }

    protected override async Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext context, CancellationToken ct)
    {
        details.Summary = "Change the payment settings";
        details.Before = await database.RunInOneStepAsync(
            async () =>
            {
                var next = await stripe.GetAsync();
                context.CheckState(GetState(next));
                var old = GetValues(next);
                // Empty keys keep the saved ones
                next.SecretKey = "";
                next.WebhookSecret = "";
                await stripe.SaveAsync(Merge(next, arguments));
                return old;
            },
            ct);
        return new RequestOutcome(GetValues(await stripe.GetAsync()));
    }

    private static string GetState(StripeSettings settings) => RequestPreview.HashOf(
        GetValues(settings),
        !string.IsNullOrWhiteSpace(settings.SecretKey),
        !string.IsNullOrWhiteSpace(settings.WebhookSecret));

    private static object GetValues(StripeSettings settings) => new
    {
        settings.Enabled,
        settings.Currency,
        settings.AutomaticTax,
        settings.TaxBehavior,
        settings.TaxCode,
        settings.GuestLinkDays,
        settings.GuestMaxDownloads
    };

    private static StripeSettings Merge(StripeSettings settings, Arguments arguments)
    {
        settings.Enabled = arguments.Enabled ?? settings.Enabled;
        settings.Currency = arguments.Currency?.Trim().ToLowerInvariant() ?? settings.Currency;
        settings.AutomaticTax = arguments.AutomaticTax ?? settings.AutomaticTax;
        settings.TaxBehavior = arguments.TaxBehavior?.Trim().ToLowerInvariant() ?? settings.TaxBehavior;
        settings.TaxCode = arguments.TaxCode?.Trim() ?? settings.TaxCode;
        settings.GuestLinkDays = arguments.GuestLinkDays ?? settings.GuestLinkDays;
        settings.GuestMaxDownloads = arguments.GuestMaxDownloads ?? settings.GuestMaxDownloads;
        return settings;
    }

    [GeneratedRegex(@"^[A-Za-z0-9_]{0,50}\z")]
    private static partial Regex TaxCodePattern();
}
