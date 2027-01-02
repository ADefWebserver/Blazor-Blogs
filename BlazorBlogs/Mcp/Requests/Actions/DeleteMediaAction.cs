using BlazorBlogs.Data;

namespace BlazorBlogs.Mcp.Requests.Actions;

public sealed class DeleteMediaAction(MediaLibraryService media, McpAuditDetails details)
    : McpRequestAction<DeleteMediaAction.Arguments>
{
    private const int MaxListedFiles = 50;

    public sealed record Arguments(string Path);

    protected override async Task<RequestPreview> PreviewAsync(Arguments arguments, CancellationToken ct)
    {
        var isFolder = media.IsFolder(arguments.Path);
        var path = arguments.Path.Replace('\\', '/').TrimEnd('/');
        if (isFolder && media.List(path).Path is "uploads")
            throw ContentAdministrationService.Invalid("The folder uploads itself cannot be deleted.", "path");

        var files = media.ListFiles(path);
        var usage = await media.FindUsageAsync(path, ct);
        var warnings = new List<string> { "This cannot be undone." };
        if (usage.IsUsed)
            warnings.Insert(0, "This is still used on the site. Pictures will be missing there.");

        return new RequestPreview(
            isFolder ? $"Delete the folder {McpText.Cut(path, 300)} with {files.Count} files" : $"Delete the file {McpText.Cut(path, 300)}",
            // The column holds 200 characters
            McpText.Cut(path, 190),
            [
                new("Path", path, null),
                new("Number of files", files.Count.ToString(), null),
                new("Files", string.Join("\n", files.Take(MaxListedFiles).Select(x => $"{x.Path} ({x.Size:N0} bytes)"))
                    + (files.Count > MaxListedFiles ? $"\nand {files.Count - MaxListedFiles} more" : ""), null),
                new("Used in", Describe(usage), null)
            ],
            warnings,
            RequestPreview.HashOf(path, files.Select(x => new { x.Path, x.Size, x.ChangedUtc })));
    }

    protected override Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext context, CancellationToken ct)
    {
        details.Summary = $"Delete {McpText.Cut(arguments.Path, 300)}";
        media.Delete(arguments.Path);
        return Task.FromResult(new RequestOutcome(new { deletedPath = arguments.Path }));
    }

    private static string Describe(MediaUsage usage)
    {
        var places = new List<string>();
        if (usage.PostIds.Count > 0)
            places.Add($"posts {string.Join(", ", usage.PostIds)}");
        if (usage.NewsletterIds.Count > 0)
            places.Add($"newsletters {string.Join(", ", usage.NewsletterIds)}");
        if (usage.UsedAsLogo)
            places.Add("the logo of the site");
        if (usage.UsedInHeader)
            places.Add("the header of the site");
        return places.Count == 0 ? "Not used" : string.Join("; ", places);
    }
}
