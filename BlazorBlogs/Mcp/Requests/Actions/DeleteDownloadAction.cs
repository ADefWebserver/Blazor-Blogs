using BlazorBlogs.Data;

namespace BlazorBlogs.Mcp.Requests.Actions;

public sealed class DeleteDownloadAction(DownloadAdministrationService downloads, McpAuditDetails details)
    : McpRequestAction<DeleteDownloadAction.Arguments>
{
    public sealed record Arguments(int DownloadId);

    protected override async Task<RequestPreview> PreviewAsync(Arguments arguments, CancellationToken ct)
    {
        var download = await downloads.GetAsync(arguments.DownloadId, ct);
        await downloads.CheckCanDeleteAsync(download.FileId, ct);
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
            await GetStateAsync(download, ct));
    }

    protected override async Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext context, CancellationToken ct)
    {
        details.Summary = $"Delete download {arguments.DownloadId}";
        var old = await downloads.DeleteAsync(
            arguments.DownloadId,
            async download => context.CheckState(await GetStateAsync(download, ct)),
            ct);
        details.Before = new { old.Title, old.Price, old.Description };
        return new RequestOutcome(new { deletedDownloadId = old.FileId });
    }

    private async Task<string> GetStateAsync(DownloadDetails download, CancellationToken ct) =>
        RequestPreview.HashOf(download.Version, await downloads.GetPathAsync(download.FileId, ct), download.PaidPurchases);
}
