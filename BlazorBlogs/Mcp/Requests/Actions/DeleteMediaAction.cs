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
        var path = GetPath(arguments);
        if (isFolder && media.List(path).Path is "uploads")
            throw ContentAdministrationService.Invalid("The folder uploads itself cannot be deleted.", "path");

        var entries = media.ListEntries(path);
        var files = entries.Where(x => !x.IsFolder).ToList();
        var folders = entries.Where(x => x.IsFolder).ToList();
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
                .. folders.Count == 0 ? (RequestChange[])[] :
                [
                    new("Folders in it", string.Join("\n", folders.Take(MaxListedFiles).Select(x => x.Path))
                        + (folders.Count > MaxListedFiles ? $"\nand {folders.Count - MaxListedFiles} more" : ""), null)
                ],
                new("Used in", Describe(usage), null)
            ],
            warnings,
            GetState(path, entries, usage));
    }

    protected override async Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext context, CancellationToken ct)
    {
        details.Summary = $"Delete {McpText.Cut(arguments.Path, 300)}";
        var path = GetPath(arguments);
        var usage = await media.FindUsageAsync(path, ct);
        media.Delete(path, entries => context.CheckState(GetState(path, entries, usage)));
        return new RequestOutcome(new { deletedPath = arguments.Path });
    }

    private static string GetPath(Arguments arguments) => arguments.Path.Replace('\\', '/').TrimEnd('/');

    // Everything that the approver has seen. The time of a folder is left out: it also
    // changes when nothing in the list does.
    private static string GetState(string path, IReadOnlyList<MediaItem> entries, MediaUsage usage) => RequestPreview.HashOf(
        path,
        entries.Select(x => new { x.Path, x.IsFolder, x.Size, ChangedUtc = x.IsFolder ? (DateTime?)null : x.ChangedUtc }),
        Describe(usage));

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
