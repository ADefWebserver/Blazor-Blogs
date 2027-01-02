namespace BlazorBlogs.Mcp;

/// <summary>The values of the column Status in McpRequests and McpUploads.</summary>
public static class McpStatus
{
    public const string Waiting = "Waiting";
    public const string Running = "Running";
    public const string Approved = "Approved";
    public const string Done = "Done";
    public const string Failed = "Failed";
    public const string Stale = "Stale";
    public const string Rejected = "Rejected";
    public const string Cancelled = "Cancelled";
    /// <summary>Never stored: calculated when a row is read.</summary>
    public const string Expired = "Expired";

    public static readonly IReadOnlyList<string> All =
        [Waiting, Running, Approved, Done, Failed, Stale, Rejected, Cancelled, Expired];
}
