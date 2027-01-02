namespace BlazorBlogs.Data.Models;

/// <summary>
/// A change that an assistant asked for and that an administrator approves on the website.
/// Token and user are copies without a foreign key, so that the row outlives both.
/// </summary>
public sealed class McpRequest
{
    public Guid RequestId { get; set; }
    public Guid TokenId { get; set; }
    public string TokenName { get; set; } = "";
    public string RequestedByUserId { get; set; } = "";
    public string RequestedBy { get; set; } = "";
    public string Action { get; set; } = "";
    public string ArgumentsJson { get; set; } = "";
    public string ArgumentsHash { get; set; } = "";
    public string TargetId { get; set; }
    public string Summary { get; set; } = "";
    public string PreviewJson { get; set; } = "";
    public string StateHash { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public string DecidedBy { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
    /// <summary>Only for the action campaign_send.</summary>
    public string ProgressJson { get; set; }
    public string ResultJson { get; set; }
    public string Error { get; set; }
}
