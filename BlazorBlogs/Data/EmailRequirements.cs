using BlazorBlogs.Mcp;
using BlazorBlogs.Data.Models;

namespace BlazorBlogs.Data;

/// <summary>Checks the settings that an email needs, before anything is asked or sent.</summary>
public static class EmailRequirements
{
    /// <exception cref="McpToolException">"not_configured", with the names of the missing settings.</exception>
    public static void CheckMailServer(GeneralSettings settings) => Check(settings, withSiteUrl: false);

    /// <summary>
    /// For an email with links. The address of the current request is never used instead:
    /// it may be an internal one.
    /// </summary>
    /// <returns>The address of the site, with a slash at the end.</returns>
    public static string CheckMailServerAndGetSiteUrl(GeneralSettings settings) => Check(settings, withSiteUrl: true);

    private static string Check(GeneralSettings settings, bool withSiteUrl)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(settings.SMTPServer))
            missing.Add("smtpServer");
        if (string.IsNullOrWhiteSpace(settings.SMTPFromEmail))
            missing.Add("smtpFromEmail");

        string siteUrl = null;
        if (withSiteUrl)
        {
            try
            {
                siteUrl = SiteUrlService.NormalizeBaseUrl(settings.SiteBaseUrl, null);
            }
            catch (UriFormatException)
            {
                missing.Add("siteBaseUrl");
            }
        }

        return missing.Count == 0
            ? siteUrl
            : throw new McpToolException(
                McpErrors.NotConfigured,
                "Emails are not set up. An administrator can do that on the Settings page.",
                new { missing });
    }
}
