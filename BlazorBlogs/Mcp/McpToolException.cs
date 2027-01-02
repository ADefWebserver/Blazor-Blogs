namespace BlazorBlogs.Mcp;

/// <summary>An error that the assistant may see, with one of the codes in <see cref="McpErrors"/>.</summary>
public sealed class McpToolException(string code, string message, object details = null) : Exception(message)
{
    public string Code { get; } = code;
    public object Details { get; } = details;
}

public static class McpErrors
{
    public const string NotFound = "not_found";
    public const string ValidationFailed = "validation_failed";
    public const string Stale = "stale";
    public const string Conflict = "conflict";
    public const string Forbidden = "forbidden";
    public const string RateLimited = "rate_limited";
    public const string TooManyWaiting = "too_many_waiting";
    public const string NeedsApproval = "needs_approval";
    public const string NotConfigured = "not_configured";
    public const string NewsletterOff = "newsletter_off";
    public const string Busy = "busy";
    public const string ResultTooLarge = "result_too_large";
    public const string Unavailable = "unavailable";
    public const string InternalError = "internal_error";
}
