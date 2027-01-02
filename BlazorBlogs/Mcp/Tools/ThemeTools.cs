using System.ComponentModel;
using System.Text.Json;
using BlazorBlogs.Data;
using BlazorBlogs.Mcp.Requests;
using ModelContextProtocol.Server;

namespace BlazorBlogs.Mcp.Tools;

[McpServerToolType]
public sealed class ThemeTools(McpCallerAccessor callers, IThemePackageService themes, McpRequestSender requests)
{
    private const string ReasonText = "Why, in 1 to 500 characters. The administrator sees it.";

    [McpServerTool(Name = "list_themes", Title = "List themes", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read)]
    [Description("Lists the installed themes. If none is active, the site has the built-in look. A new theme needs create_upload_link.")]
    public async Task<object> ListThemes(CancellationToken ct = default)
    {
        var active = await themes.GetActivePackageIdAsync(ct);
        var list = await themes.ListAsync(ct);
        return new
        {
            themes = list.Select(x => new
            {
                themeId = x.ThemePackageId,
                name = McpText.Cut(x.Name),
                version = x.Version,
                active = x.ThemePackageId == active
            }),
            total = list.Count
        };
    }

    [McpServerTool(Name = "get_theme", Title = "Get a theme", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read)]
    [Description("Returns the manifest of a theme, and a link where an administrator sees the site with it.")]
    public async Task<object> GetTheme(
        [Description("The id from list_themes.")] Guid themeId,
        CancellationToken ct = default)
    {
        var caller = await callers.GetAsync();
        var theme = await themes.GetAsync(themeId, ct)
            ?? throw new KeyNotFoundException($"There is no theme {themeId}.");
        return new
        {
            themeId,
            name = theme.Name,
            version = theme.Version,
            active = themeId == await themes.GetActivePackageIdAsync(ct),
            createdUtc = McpTime.Utc(theme.CreatedUtc),
            manifest = McpJson.Deserialize<JsonElement>(theme.ManifestJson),
            previewUrl = $"{caller.BaseUrl.TrimEnd('/')}/settings/themes/preview/{themeId}"
        };
    }

    [McpServerTool(Name = "request_activate_theme", Title = "Ask to use a theme", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator to use an installed theme for all visitors. Changes nothing until the request is approved on the website.")]
    public Task<object> RequestActivateTheme(
        [Description("The id from list_themes.")] Guid themeId,
        [Description(ReasonText)] string reason,
        CancellationToken ct = default) =>
        requests.AskAsync("activate_theme", new { themeId }, reason, ct);

    [McpServerTool(Name = "request_deactivate_theme", Title = "Ask for the built-in look", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator to go back to the built-in look. The theme stays installed. Changes nothing until the request is approved on the website.")]
    public Task<object> RequestDeactivateTheme(
        [Description(ReasonText)] string reason,
        CancellationToken ct = default) =>
        requests.AskAsync("deactivate_theme", new { }, reason, ct);

    [McpServerTool(Name = "request_delete_theme", Title = "Ask to delete a theme", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator to delete a theme that is not active. Changes nothing until the request is approved on the website.")]
    public Task<object> RequestDeleteTheme(
        [Description("The id from list_themes.")] Guid themeId,
        [Description(ReasonText)] string reason,
        CancellationToken ct = default) =>
        requests.AskAsync("delete_theme", new { themeId }, reason, ct);
}
