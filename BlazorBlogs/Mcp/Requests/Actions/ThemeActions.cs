using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;

namespace BlazorBlogs.Mcp.Requests.Actions;

public sealed record ThemeArguments(Guid ThemeId);

public sealed class ActivateThemeAction(IThemePackageService themes, McpAuditDetails details)
    : McpRequestAction<ThemeArguments>
{
    protected override async Task<RequestPreview> PreviewAsync(ThemeArguments arguments, CancellationToken ct)
    {
        var (theme, active) = await ThemeRequests.GetAsync(themes, arguments.ThemeId, ct);
        if (active?.ThemePackageId == theme.ThemePackageId)
            throw new McpToolException(McpErrors.Conflict, "This theme is already active.");

        // Says at once if a file is missing or has changed
        await themes.GetStylesheetUrlAsync(theme.ThemePackageId, ct);
        return new RequestPreview(
            $"Use the theme {ThemeRequests.GetName(theme)}",
            theme.ThemePackageId.ToString(),
            [new("Theme", ThemeRequests.GetName(active), ThemeRequests.GetName(theme))],
            ["Every visitor sees the new look at once."],
            RequestPreview.HashOf(theme.ThemePackageId, active?.ThemePackageId));
    }

    protected override async Task<RequestOutcome> RunAsync(ThemeArguments arguments, RequestRunContext context, CancellationToken ct)
    {
        details.Summary = $"Use the theme {arguments.ThemeId}";
        details.Before = new { activeThemeId = await themes.GetActivePackageIdAsync(ct) };
        await themes.ActivateAsync(arguments.ThemeId, ct);
        return new RequestOutcome(new { activeThemeId = arguments.ThemeId });
    }
}

public sealed class DeactivateThemeAction(IThemePackageService themes, McpAuditDetails details)
    : McpRequestAction<DeactivateThemeAction.Arguments>
{
    public sealed record Arguments;

    protected override async Task<RequestPreview> PreviewAsync(Arguments arguments, CancellationToken ct)
    {
        if (await themes.GetActivePackageIdAsync(ct) is not Guid activeId)
            throw new McpToolException(McpErrors.Conflict, "No theme is active. The site has the built-in look.");

        var active = await themes.GetAsync(activeId, ct);
        return new RequestPreview(
            "Go back to the built-in look",
            activeId.ToString(),
            [new("Theme", active is null ? activeId.ToString() : ThemeRequests.GetName(active), ThemeRequests.GetName(null))],
            ["Every visitor sees the new look at once. The theme stays installed."],
            RequestPreview.HashOf(activeId));
    }

    protected override async Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext context, CancellationToken ct)
    {
        details.Summary = "Go back to the built-in look";
        details.Before = new { activeThemeId = await themes.GetActivePackageIdAsync(ct) };
        await themes.DeactivateAsync(ct);
        return new RequestOutcome(new { activeThemeId = (Guid?)null });
    }
}

public sealed class DeleteThemeAction(IThemePackageService themes, McpAuditDetails details)
    : McpRequestAction<ThemeArguments>
{
    protected override async Task<RequestPreview> PreviewAsync(ThemeArguments arguments, CancellationToken ct)
    {
        var (theme, active) = await ThemeRequests.GetAsync(themes, arguments.ThemeId, ct);
        if (active?.ThemePackageId == theme.ThemePackageId)
            throw new McpToolException(McpErrors.Conflict, "This theme is active. Ask for request_deactivate_theme or another theme first.");

        return new RequestPreview(
            $"Delete the theme {ThemeRequests.GetName(theme)}",
            theme.ThemePackageId.ToString(),
            [new("Theme", ThemeRequests.GetName(theme), null)],
            ["The files of the theme are deleted. This cannot be undone."],
            RequestPreview.HashOf(theme.ThemePackageId, false));
    }

    protected override async Task<RequestOutcome> RunAsync(ThemeArguments arguments, RequestRunContext context, CancellationToken ct)
    {
        details.Summary = $"Delete the theme {arguments.ThemeId}";
        await themes.DeleteAsync(arguments.ThemeId, ct);
        return new RequestOutcome(new { deletedThemeId = arguments.ThemeId });
    }
}

internal static class ThemeRequests
{
    /// <summary>The theme, and the active one or null.</summary>
    public static async Task<(ThemePackage Theme, ThemePackage Active)> GetAsync(
        IThemePackageService themes,
        Guid themeId,
        CancellationToken ct)
    {
        var theme = await themes.GetAsync(themeId, ct)
            ?? throw new KeyNotFoundException($"There is no theme {themeId}.");
        var active = await themes.GetActivePackageIdAsync(ct) is Guid activeId ? await themes.GetAsync(activeId, ct) : null;
        return (theme, active);
    }

    public static string GetName(ThemePackage theme) =>
        theme is null ? "The built-in look" : $"\"{McpText.Cut(theme.Name)}\" {McpText.Cut(theme.Version)}";
}
