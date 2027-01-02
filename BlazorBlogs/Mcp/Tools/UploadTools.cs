using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace BlazorBlogs.Mcp.Tools;

[McpServerToolType]
public sealed class UploadTools(McpCallerAccessor callers, McpUploadService uploads, McpAuditDetails details)
{
    [McpServerTool(Name = "create_upload_link", Title = "Create an upload link", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Write)]
    [Description("Creates a link where the user uploads one file in the browser: a picture, a ZIP file for visitors to download, or a theme package. You cannot send the file yourself. Give the user the link, then call get_upload.")]
    public async Task<object> CreateUploadLink(
        [Description("image (PNG, JPEG, GIF or WebP up to 10 MB), download (ZIP) or theme (ZIP up to 10 MB).")] string kind,
        [Description("Only for an image: an existing folder, for example uploads/trip. The default is uploads.")] string folder = null,
        [Description("Only for a download: the title. The default is the name of the file.")] string title = null,
        [Description("Only for a download: the price in the currency of the site. The default, 0, is free.")] decimal? price = null,
        [Description("Only for a download: the description, up to 4,000 characters of plain text.")] string description = null,
        CancellationToken ct = default)
    {
        details.Summary = "Create an upload link";
        var caller = await callers.GetAsync();
        var upload = await uploads.CreateAsync(caller, kind, new McpUploadDetails(folder, title, price, description), ct);
        details.TargetId = upload.UploadId.ToString();
        details.Summary = $"Create an upload link ({upload.Kind})";
        return new
        {
            uploadId = upload.UploadId,
            uploadUrl = McpUploadService.GetUrl(caller, upload.UploadId),
            expiresUtc = upload.ExpiresUtc,
            next = "Ask the user to open uploadUrl and choose the file, then call get_upload."
        };
    }

    [McpServerTool(Name = "get_upload", Title = "Get an upload", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read)]
    [Description("Returns whether the file has arrived, and its path, downloadId or themeId. Use the path of an image as src in a post. A theme stays inactive until request_activate_theme is approved.")]
    public async Task<object> GetUpload(
        [Description("The id of the upload.")] Guid uploadId,
        CancellationToken ct = default)
    {
        var caller = await callers.GetAsync();
        var upload = await uploads.GetAsync(uploadId, caller.UserId, ct)
            ?? throw new McpToolException(McpErrors.NotFound, "There is no such upload of this user.");
        return new
        {
            uploadId,
            kind = upload.Kind,
            status = upload.Interrupted
                ? "Interrupted: the site stopped while it stored the file. Check the list, and create a new link if the file is missing."
                : upload.Status,
            result = upload.ResultJson is null ? (JsonElement?)null : McpJson.Deserialize<JsonElement>(upload.ResultJson),
            error = upload.Error,
            expiresUtc = upload.Status == McpStatus.Waiting ? upload.ExpiresUtc : (DateTime?)null,
            uploadUrl = upload.Status == McpStatus.Waiting ? McpUploadService.GetUrl(caller, uploadId) : null
        };
    }
}
