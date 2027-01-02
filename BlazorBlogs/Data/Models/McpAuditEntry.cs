namespace BlazorBlogs.Data.Models;

/// <summary>One change, or one read of personal data, by an assistant, an approval or an upload.</summary>
public sealed class McpAuditEntry
{
    public long AuditId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public Guid? TokenId { get; set; }
    public string TokenName { get; set; }
    public string UserName { get; set; } = "";
    public string Tool { get; set; } = "";
    public string TargetId { get; set; }
    /// <summary>The request or the upload.</summary>
    public Guid? ReferenceId { get; set; }
    /// <summary>Started, Ok or an error code.</summary>
    public string Outcome { get; set; } = "";
    public string Summary { get; set; } = "";
    public string BeforeJson { get; set; }
    public int DurationMs { get; set; }
    public string IpAddress { get; set; }
}
