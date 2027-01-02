using System.ComponentModel;
using System.Text.Json;
using BlazorBlogs.Mcp.Requests;
using ModelContextProtocol.Server;

namespace BlazorBlogs.Mcp.Tools;

[McpServerToolType]
public sealed class RequestTools(McpCallerAccessor callers, McpRequestService requests, McpAuditDetails details)
{
    [McpServerTool(Name = "list_requests", Title = "List requests", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read, PersonalData = true)]
    [Description("Lists the changes that this user has asked for with request_ tools, the newest first, 20 a page.")]
    public async Task<object> ListRequests(
        [Description("Only this status: Waiting, Running, Approved, Done, Failed, Stale, Rejected, Cancelled or Expired.")] string status = null,
        [Description("The page, from 1.")] int page = 1,
        CancellationToken ct = default)
    {
        details.Summary = "List requests";
        var caller = await callers.GetAsync();
        var list = await requests.ListAsync(status, caller.UserId, page, ct);
        return new
        {
            requests = list.Items.Select(x => new
            {
                requestId = x.RequestId,
                action = x.Action,
                status = GetStatus(x),
                summary = McpText.Cut(x.Summary),
                createdUtc = x.CreatedUtc,
                approvalUrl = McpRequestSender.GetUrl(caller, x.RequestId)
            }),
            page = list.Page,
            pageSize = list.PageSize,
            total = list.Total
        };
    }

    [McpServerTool(Name = "get_request", Title = "Get a request", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read, PersonalData = true)]
    [Description("Returns the status of a request, what it changes, and its result or error. Only Done means that the change has happened. Approved means that send_campaign_batch may now send.")]
    public async Task<object> GetRequest(
        [Description("The id of the request.")] Guid requestId,
        CancellationToken ct = default)
    {
        details.TargetId = requestId.ToString();
        details.Summary = "Read a request";
        var caller = await callers.GetAsync();
        var request = await requests.GetAsync(requestId, caller.UserId, ct) ?? throw NotFound();
        return new
        {
            requestId,
            action = request.Action,
            status = GetStatus(request),
            summary = request.Summary,
            reason = request.Reason,
            createdUtc = request.CreatedUtc,
            expiresUtc = request.Status is McpStatus.Waiting or McpStatus.Approved ? request.ExpiresUtc : (DateTime?)null,
            decidedUtc = request.DecidedUtc,
            finishedUtc = request.FinishedUtc,
            result = request.ResultJson is null ? (JsonElement?)null : McpJson.Deserialize<JsonElement>(request.ResultJson),
            error = request.Error,
            warnings = request.Warnings,
            untrusted = new
            {
                // An approver sees up to 4,000 characters of each value, which is too much here
                changes = request.Changes.Select(x => new { x.Label, before = McpText.Cut(x.Before, 500), after = McpText.Cut(x.After, 500) })
            },
            approvalUrl = McpRequestSender.GetUrl(caller, requestId)
        };
    }

    [McpServerTool(Name = "cancel_request", Title = "Cancel a request", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Write)]
    [Description("Cancels a request that still waits, or stops an approved campaign. Emails that were already sent stay sent.")]
    public async Task<object> CancelRequest(
        [Description("The id of the request.")] Guid requestId,
        CancellationToken ct = default)
    {
        details.TargetId = requestId.ToString();
        details.Summary = "Cancel a request";
        var caller = await callers.GetAsync();
        var cancelled = await requests.CancelAsync(requestId, caller.UserId, ct);
        var request = await requests.GetAsync(requestId, caller.UserId, ct) ?? throw NotFound();
        if (!cancelled)
            throw new McpToolException(
                McpErrors.Conflict,
                $"The request can no longer be cancelled. Its status is {GetStatus(request)}.");
        return new { requestId, status = request.Status };
    }

    private static string GetStatus(McpRequestInfo request) =>
        request.Interrupted ? "Interrupted: the site stopped during the change. Check the result." : request.Status;

    private static McpToolException NotFound() =>
        new(McpErrors.NotFound, "There is no such request of this user.");
}
