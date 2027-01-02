using System.ComponentModel;
using BlazorBlogs.Data;
using BlazorBlogs.Mcp.Requests;
using ModelContextProtocol.Server;

namespace BlazorBlogs.Mcp.Tools;

[McpServerToolType]
public sealed class MediaTools(MediaLibraryService media, McpRequestSender requests, McpAuditDetails details)
{
    private const int PageSize = 50;

    [McpServerTool(Name = "list_media", Title = "List pictures and folders", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read)]
    [Description("Lists a folder of the media library, folders first, 50 a page. Use the path of a picture as src in posts and newsletters.")]
    public object ListMedia(
        [Description("The folder, for example uploads/trip. The default is the top folder, uploads.")] string folder = null,
        [Description("The page, from 1.")] int page = 1)
    {
        ContentAdministrationService.CheckPage(page);
        var list = media.List(folder);
        return new
        {
            folder = list.Path,
            items = list.Items.Skip((page - 1) * PageSize).Take(PageSize).Select(x => new
            {
                path = x.Path,
                isFolder = x.IsFolder,
                size = x.IsFolder ? (long?)null : x.Size,
                changedUtc = McpTime.Utc(x.ChangedUtc)
            }),
            page,
            pageSize = PageSize,
            total = list.Items.Count
        };
    }

    [McpServerTool(Name = "create_media_folder", Title = "Create a folder for pictures", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Write)]
    [Description("Creates a folder in the media library.")]
    public object CreateMediaFolder(
        [Description("The name of the new folder, up to 100 characters.")] string name,
        [Description("The folder around it, for example uploads/trip. The default is the top folder, uploads.")] string parent = null)
    {
        details.Summary = "Create a media folder";
        var path = media.CreateFolder(parent, name);
        details.TargetId = McpText.Cut(path, 190);
        details.Summary = $"Create the folder {McpText.Cut(path, 300)}";
        return new { path };
    }

    [McpServerTool(Name = "request_delete_media", Title = "Ask to delete a picture or folder", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator to delete a file, or a folder with everything in it. Changes nothing until the request is approved on the website.")]
    public Task<object> RequestDeleteMedia(
        [Description("The path from list_media, for example uploads/trip/beach.png.")] string path,
        [Description("Why, in 1 to 500 characters. The administrator sees it.")] string reason,
        CancellationToken ct = default) =>
        requests.AskAsync("delete_media", new { path }, reason, ct);
}
