using System.ComponentModel;
using BlazorBlogs.Data;
using BlazorBlogs.Mcp.Requests;
using ModelContextProtocol.Server;

namespace BlazorBlogs.Mcp.Tools;

[McpServerToolType]
public sealed class DownloadTools(
    McpCallerAccessor callers,
    DownloadAdministrationService downloads,
    McpRequestSender requests,
    McpAuditService audit,
    McpAuditDetails details)
{
    [McpServerTool(Name = "list_downloads", Title = "List downloads", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read)]
    [Description("Lists the files that visitors can download or buy, 20 a page. A new download needs create_upload_link.")]
    public async Task<object> ListDownloads(
        [Description("The page, from 1.")] int page = 1,
        CancellationToken ct = default)
    {
        var list = await downloads.ListAsync(page, ct);
        return new
        {
            downloads = list.Items.Select(x => new
            {
                downloadId = x.FileId,
                title = McpText.Cut(x.Title),
                price = x.Price,
                downloadCount = x.DownloadCount,
                description = McpText.Cut(x.Description)
            }),
            page = list.Page,
            pageSize = list.PageSize,
            total = list.Total
        };
    }

    [McpServerTool(Name = "get_download", Title = "Get a download", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read)]
    [Description("Returns a download with its whole description and its version.")]
    public async Task<object> GetDownload(
        [Description("The id of the download.")] int downloadId,
        CancellationToken ct = default) =>
        ToResult(await downloads.GetAsync(downloadId, ct));

    [McpServerTool(Name = "update_download", Title = "Update a download", ReadOnly = false, Destructive = true)]
    [McpToolInfo(McpToolKind.Write)]
    [Description("Changes the title, price or description of a download at once. Send only the fields that change. The file itself cannot be replaced.")]
    public async Task<object> UpdateDownload(
        [Description("The id of the download.")] int downloadId,
        [Description("The version from get_download.")] string version,
        [Description("The new title, 1 to 500 characters of plain text.")] string title = null,
        [Description("The new price in the currency of the site, for example 9.99. 0 is free.")] decimal? price = null,
        [Description("The new description, up to 4,000 characters of plain text.")] string description = null,
        CancellationToken ct = default)
    {
        var caller = await callers.GetAsync();
        details.TargetId = downloadId.ToString();
        details.Summary = $"Update download {downloadId}";
        return ToResult(await downloads.UpdateAsync(
            downloadId,
            version,
            new DownloadPatch(title, price, description),
            async old =>
            {
                details.Before = new { old.Title, old.Price, old.Description };
                await audit.SaveBeforeAsync(McpAuditSubject.From(caller), "update_download", details, ct);
            },
            ct));
    }

    [McpServerTool(Name = "request_delete_download", Title = "Ask to delete a download", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator to delete a download and its file. Impossible if somebody has paid for it. Changes nothing until the request is approved on the website.")]
    public Task<object> RequestDeleteDownload(
        [Description("The id of the download.")] int downloadId,
        [Description("Why, in 1 to 500 characters. The administrator sees it.")] string reason,
        CancellationToken ct = default) =>
        requests.AskAsync("delete_download", new { downloadId }, reason, ct);

    private static object ToResult(DownloadDetails download) => new
    {
        downloadId = download.FileId,
        title = download.Title,
        price = download.Price,
        downloadCount = download.DownloadCount,
        description = download.Description,
        paidPurchases = download.PaidPurchases,
        version = download.Version
    };
}
