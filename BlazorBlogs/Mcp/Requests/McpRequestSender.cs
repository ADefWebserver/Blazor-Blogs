namespace BlazorBlogs.Mcp.Requests;

/// <summary>What every request_ tool does: store the request and return the link to its page.</summary>
public sealed class McpRequestSender(McpCallerAccessor callers, McpRequestService requests, McpAuditDetails details)
{
    public async Task<object> AskAsync(string action, object arguments, string reason, CancellationToken ct)
    {
        details.Summary = $"Ask for {action}";
        var caller = await callers.GetAsync();
        var request = await requests.CreateAsync(caller, action, arguments, reason, ct);
        details.TargetId = request.RequestId.ToString();
        return new
        {
            requestId = request.RequestId,
            status = request.Status,
            summary = request.Summary,
            warnings = request.Warnings is { Count: > 0 } warnings ? warnings : null,
            approvalUrl = GetUrl(caller, request.RequestId),
            expiresUtc = request.ExpiresUtc,
            next = request.Status == McpStatus.Waiting
                ? "Nothing has changed yet. Ask the user to open approvalUrl, then call get_request."
                : null
        };
    }

    public static string GetUrl(McpCaller caller, Guid requestId) =>
        $"{caller.BaseUrl.TrimEnd('/')}/assistants/requests/{requestId}";
}
