using System.Globalization;
using System.Net.Mail;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using BlazorBlogs.Data.Models;
using BlazorBlogs.Mcp;
using Microsoft.EntityFrameworkCore;

namespace BlazorBlogs.Data;

/// <summary>Values to change in the site settings. Null leaves a value as it is.</summary>
public sealed record SiteSettingsPatch
{
    public string ApplicationName { get; init; }
    public string ApplicationLogo { get; init; }
    public string ApplicationHeaderHtml { get; init; }
    public bool? ApplicationHeaderEnabled { get; init; }
    public string SiteBaseUrl { get; init; }
    public string ThemeAccentColor { get; init; }
    public bool? GoogleSiteSearchEnabled { get; init; }
    public bool? NewsletterEnabled { get; init; }
    public bool? AllowRegistration { get; init; }
    public bool? VerifiedRegistration { get; init; }
    public bool? DisqusEnabled { get; init; }
    public string DisqusShortName { get; init; }
    public string GoogleTrackingId { get; init; }
    public string SmtpServer { get; init; }

    /// <summary>"Anonymous", "Basic" or "NTLM".</summary>
    public string SmtpAuthentication { get; init; }

    public bool? SmtpSecure { get; init; }
    public string SmtpUserName { get; init; }
    public string SmtpFromEmail { get; init; }

    /// <summary>Only for the Settings page. Never part of a request.</summary>
    [JsonIgnore]
    public string SmtpPassword { get; init; }

    /// <summary>"Raw" or "Rich". Only for the Settings page. Without it, a new header opens as HTML source.</summary>
    [JsonIgnore]
    public string ApplicationHeaderEditorMode { get; init; }
}

/// <param name="Name">The name of the argument, for example "smtpServer".</param>
public sealed record SettingChange(string Name, string Label, string Before, string After);

public sealed record SettingProblem(string Name, string Message);

/// <summary>Saves the site settings for the Settings page and for tools.</summary>
public sealed partial class SettingsUpdateService(
    BlazorBlogsContext context,
    GeneralSettingsService settings,
    HtmlContentGuard guard,
    MediaLibraryService media)
{
    // The size of the column
    private const int MaxLength = 4000;
    private static readonly string[] AuthenticationNames = ["Anonymous", "Basic", "NTLM"];

    private sealed record Field(
        string Name,
        string Label,
        string SettingName,
        Func<SiteSettingsPatch, string> GetNew,
        Func<GeneralSettings, string> GetCurrent);

    private static readonly Field[] Fields =
    [
        new("applicationName", "Site name", "ApplicationName", x => x.ApplicationName, x => x.ApplicationName),
        new("applicationLogo", "Logo", "ApplicationLogo", x => x.ApplicationLogo, x => x.ApplicationLogo),
        new("applicationHeaderHtml", "Header (HTML)", "ApplicationHeader", x => x.ApplicationHeaderHtml, x => x.ApplicationHeader),
        new("applicationHeaderEnabled", "Show the header", "ApplicationHeaderEnabled",
            x => x.ApplicationHeaderEnabled?.ToString(), x => x.ApplicationHeaderEnabled.ToString()),
        new("siteBaseUrl", "Site address", "SiteBaseUrl", x => x.SiteBaseUrl, x => x.SiteBaseUrl),
        new("themeAccentColor", "Accent color", "ThemeAccentColor", x => x.ThemeAccentColor, x => x.ThemeAccentColor),
        new("googleSiteSearchEnabled", "Google site search", "GoogleSiteSearchEnabled",
            x => x.GoogleSiteSearchEnabled?.ToString(), x => x.GoogleSiteSearchEnabled.ToString()),
        new("newsletterEnabled", "Newsletter", "NewsletterEnabled",
            x => x.NewsletterEnabled?.ToString(), x => x.NewsletterEnabled.ToString()),
        new("allowRegistration", "Visitors can register", "AllowRegistration",
            x => x.AllowRegistration?.ToString(), x => x.AllowRegistration.ToString()),
        new("verifiedRegistration", "Registration needs a confirmed address", "VerifiedRegistration",
            x => x.VerifiedRegistration?.ToString(), x => x.VerifiedRegistration.ToString()),
        new("disqusEnabled", "Disqus comments", "DisqusEnabled",
            x => x.DisqusEnabled?.ToString(), x => (bool.TryParse(x.DisqusEnabled, out var on) && on).ToString()),
        new("disqusShortName", "Disqus short name", "DisqusShortName", x => x.DisqusShortName, x => x.DisqusShortName),
        new("googleTrackingId", "Google tracking ID", "GoogleTrackingID", x => x.GoogleTrackingId, x => x.GoogleTrackingID),
        new("smtpServer", "Mail server", "SMTPServer", x => x.SmtpServer, x => x.SMTPServer),
        // The name is spelled so in the database
        new("smtpAuthentication", "Mail server sign-in", AuthenticationSetting,
            x => x.SmtpAuthentication, x => GetAuthenticationName(x.SMTPAuthendication)),
        new("smtpSecure", "Encrypted connection to the mail server", "SMTPSecure",
            x => x.SmtpSecure?.ToString(), x => x.SMTPSecure.ToString()),
        new("smtpUserName", "Mail server user name", "SMTPUserName", x => x.SmtpUserName, x => x.SMTPUserName),
        new("smtpFromEmail", "Sender address", "SMTPFromEmail", x => x.SmtpFromEmail, x => x.SMTPFromEmail)
    ];

    private const string AuthenticationSetting = "SMTPAuthendication";
    private const string PasswordSetting = "SMTPPassword";

    /// <summary>The fields of the patch with their stored and their new values.</summary>
    public async Task<IReadOnlyList<SettingChange>> GetChangesAsync(SiteSettingsPatch patch)
    {
        var current = await settings.GetGeneralSettingsAsync();
        return Fields
            .Where(x => x.GetNew(patch) is not null)
            .Select(x => new SettingChange(x.Name, x.Label, x.GetCurrent(current), x.GetNew(patch)))
            .ToList();
    }

    /// <summary>
    /// The rules for tools. The Settings page has fewer: an administrator may, for example,
    /// put a script into the header.
    /// </summary>
    /// <returns>What is wrong. Empty if the patch is valid.</returns>
    public async Task<IReadOnlyList<SettingProblem>> ValidateAsync(SiteSettingsPatch patch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var current = await settings.GetGeneralSettingsAsync();
        var problems = new List<SettingProblem>();
        void Check(string name, string value, Func<string, bool> isValid, string rule)
        {
            if (value is not null && !isValid(value))
                problems.Add(new(name, $"{name} {rule}"));
        }

        foreach (var field in Fields)
        {
            Check(field.Name, field.GetNew(patch), x => x.Length <= MaxLength, $"can have up to {MaxLength} characters.");
            if (field.Name != "applicationHeaderHtml")
                Check(field.Name, field.GetNew(patch), x => !x.Any(char.IsControl), "must be one line of plain text.");
        }

        Check("applicationName", patch.ApplicationName, x => x.Trim().Length is >= 1 and <= 200, "must have 1 to 200 characters.");
        Check("applicationLogo", patch.ApplicationLogo, IsLogo,
            "must be empty, an https address, or the path of a file from list_media.");
        Check("applicationHeaderHtml", patch.ApplicationHeaderHtml,
            x => guard.FindNewProblems(x, current.ApplicationHeader).Count == 0,
            "has HTML that a tool may not add, such as scripts, styles, forms, comments or tags that are not closed.");
        Check("siteBaseUrl", patch.SiteBaseUrl, x => x == "" || IsWebAddress(x, allowHttp: true),
            "must be empty or an absolute http or https address.");
        Check("themeAccentColor", patch.ThemeAccentColor, x => ColorPattern().IsMatch(x), "must look like #0f766e.");
        Check("disqusShortName", patch.DisqusShortName, x => x.Length <= 60 && NamePattern().IsMatch(x),
            "can have up to 60 letters, digits and hyphens.");
        Check("googleTrackingId", patch.GoogleTrackingId, x => x.Length <= 40 && NamePattern().IsMatch(x),
            "can have up to 40 letters, digits and hyphens.");
        Check("smtpServer", patch.SmtpServer, IsMailServer, "must be host or host:port, with a port from 1 to 65535.");
        Check("smtpAuthentication", patch.SmtpAuthentication, x => GetAuthenticationCode(x) is not null,
            "must be Anonymous, Basic or NTLM.");
        Check("smtpFromEmail", patch.SmtpFromEmail, IsEmailAddress, "must be an email address.");
        return problems;
    }

    /// <summary>
    /// True if saving the patch deletes the saved password of the mail server. Otherwise the
    /// next email would send that password to the new server.
    /// </summary>
    public async Task<bool> ClearsMailPasswordAsync(SiteSettingsPatch patch)
    {
        if (patch.SmtpServer is null || patch.SmtpPassword is not null)
            return false;

        var current = await settings.GetGeneralSettingsAsync();
        return !string.IsNullOrEmpty(current.SMTPPassword)
            && !GetHost(current.SMTPServer).Equals(GetHost(patch.SmtpServer), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Saves the patch in one step, without the rules of <see cref="ValidateAsync"/>.</summary>
    public async Task ApplyAsync(SiteSettingsPatch patch, CancellationToken ct)
    {
        var values = Fields
            .Where(x => x.GetNew(patch) is not null)
            .ToDictionary(x => x.SettingName, x => GetStoredValue(x, patch), StringComparer.OrdinalIgnoreCase);
        if (patch.ApplicationHeaderHtml is not null)
            values["ApplicationHeaderEditorMode"] = patch.ApplicationHeaderEditorMode ?? "Raw";
        if (patch.SmtpPassword is not null)
            values[PasswordSetting] = patch.SmtpPassword;
        else if (await ClearsMailPasswordAsync(patch))
            values[PasswordSetting] = "";

        var names = values.Keys.ToList();
        var rows = await context.Settings.Where(x => names.Contains(x.SettingName)).ToListAsync(ct);
        foreach (var (name, value) in values)
        {
            var row = rows.FirstOrDefault(x => x.SettingName.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (row is null)
            {
                row = new Settings { SettingName = name };
                context.Settings.Add(row);
                rows.Add(row);
            }

            row.SettingValue = value;
        }

        try
        {
            await context.SaveChangesAsync(ct);
        }
        finally
        {
            // The Settings page keeps this context for as long as it is open. It would compare
            // the next save with these rows, and not with what somebody else has saved since.
            foreach (var row in rows)
                context.Entry(row).State = EntityState.Detached;
        }
    }

    public static string GetAuthenticationName(string code) =>
        int.TryParse(code?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < AuthenticationNames.Length
            ? AuthenticationNames[index]
            : AuthenticationNames[0];

    private static string GetAuthenticationCode(string name)
    {
        var index = Array.FindIndex(AuthenticationNames, x => x.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        return index < 0 ? null : index.ToString(CultureInfo.InvariantCulture);
    }

    private static string GetStoredValue(Field field, SiteSettingsPatch patch)
    {
        var value = field.GetNew(patch);
        return field.SettingName switch
        {
            AuthenticationSetting => GetAuthenticationCode(value) ?? "0",
            "ApplicationHeader" => value,
            _ => value.Trim()
        };
    }

    private bool IsLogo(string value)
    {
        if (value == "" || IsWebAddress(value, allowHttp: false))
            return true;

        try
        {
            // Throws if there is no such file
            return media.ListFiles(value).Count == 1 && !media.IsFolder(value);
        }
        catch (Exception ex) when (ex is McpToolException or KeyNotFoundException)
        {
            return false;
        }
    }

    private static bool IsWebAddress(string value, bool allowHttp) =>
        Uri.TryCreate(value, UriKind.Absolute, out var address)
        && (address.Scheme == Uri.UriSchemeHttps || (allowHttp && address.Scheme == Uri.UriSchemeHttp));

    private static bool IsMailServer(string value)
    {
        var match = MailServerPattern().Match(value);
        return match.Success
            && (!match.Groups["port"].Success
                || int.Parse(match.Groups["port"].Value, CultureInfo.InvariantCulture) is >= 1 and <= 65535);
    }

    /// <summary>One plain address, without a name around it.</summary>
    public static bool IsEmailAddress(string value) =>
        value.Length <= 256 && MailAddress.TryCreate(value, out var address) && address.Address == value;

    private static string GetHost(string server) => (server ?? "").Trim().Split(':')[0];

    [GeneratedRegex(@"^#[0-9A-Fa-f]{6}\z")]
    private static partial Regex ColorPattern();

    [GeneratedRegex(@"^[A-Za-z0-9-]*\z")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,252}(:(?<port>[0-9]{1,5}))?\z")]
    private static partial Regex MailServerPattern();
}
