namespace BlazorBlogs.Data.Models;

/// <summary>An upload link that an assistant created for an administrator.</summary>
public sealed class McpUpload
{
    public Guid UploadId { get; set; }
    public Guid TokenId { get; set; }
    public string TokenName { get; set; } = "";
    public string RequestedByUserId { get; set; } = "";
    public string RequestedBy { get; set; } = "";
    public string Kind { get; set; } = "";
    public string DetailsJson { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? StartedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
    public string ResultJson { get; set; }
    public string Error { get; set; }
}
