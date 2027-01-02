using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace BlazorBlogs.Mcp.Requests.Actions;

public sealed class DeleteDownloadAction(
    DownloadAdministrationService downloads,
    BlazorBlogsContext context,
    McpAuditDetails details)
    : McpRequestAction<DeleteDownloadAction.Arguments>
{
    public sealed record Arguments(int DownloadId);

    protected override async Task<RequestPreview> PreviewAsync(Arguments arguments, CancellationToken ct)
    {
        var download = await downloads.GetAsync(arguments.DownloadId, ct);
        await downloads.CheckCanDeleteAsync(download.FileId, ct);
        var path = await context.Files.Where(x => x.FileId == download.FileId).Select(x => x.FilePath).SingleAsync(ct);
        return new RequestPreview(
            $"Delete download {download.FileId} \"{McpText.Cut(download.Title)}\"",
            download.FileId.ToString(),
            [
                new("Title", download.Title, null),
                new("Price", McpText.ShowAmount(download.Price), null),
                new("Downloaded", $"{download.DownloadCount} times", null),
                new("Description", download.Description, null)
            ],
            ["The file is deleted too. This cannot be undone."],
            RequestPreview.HashOf(download.Version, path, download.PaidPurchases));
    }

    protected override async Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext runContext, CancellationToken ct)
    {
        var old = await downloads.GetAsync(arguments.DownloadId, ct);
        details.Summary = $"Delete download {old.FileId}";
        details.Before = new { old.Title, old.Price, old.Description };
        await downloads.DeleteAsync(old.FileId, ct);
        return new RequestOutcome(new { deletedDownloadId = old.FileId });
    }
}
