using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace BlazorBlogs.Mcp.Requests.Actions;

public sealed class ClearLogsAction(BlogsService blogs, BlazorBlogsContext context, McpAuditDetails details)
    : McpRequestAction<ClearLogsAction.Arguments>
{
    public sealed record Arguments;

    // No fingerprint of a state: the log grows all the time
    protected override async Task<RequestPreview> PreviewAsync(Arguments arguments, CancellationToken ct) => new(
        "Empty the log",
        null,
        [new("Lines when the assistant asked", (await context.Logs.CountAsync(ct)).ToString(), null)],
        ["All lines are deleted, also newer ones. The activity of the assistants stays. This cannot be undone."],
        RequestPreview.NoState);

    protected override async Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext runContext, CancellationToken ct)
    {
        details.Summary = "Empty the log";
        await blogs.DeleteLogsAsync(runContext.ApproverUserName);
        return new RequestOutcome(new { cleared = true });
    }
}
