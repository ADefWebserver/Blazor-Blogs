using System.ComponentModel;
using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using BlazorBlogs.Mcp.Requests;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;

namespace BlazorBlogs.Mcp.Tools;

[McpServerToolType]
public sealed class LogTools(BlazorBlogsContext context, McpRequestSender requests, McpAuditDetails details)
{
    private const int PageSize = 20;

    [McpServerTool(Name = "list_logs", Title = "List the log", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read, PersonalData = true)]
    [Description("Lists the log of the site, the newest line first, 20 a page: posts, emails, downloads, errors. Dates are in the time of the server. Email addresses are hidden.")]
    public async Task<object> ListLogs(
        [Description("The page, from 1.")] int page = 1,
        CancellationToken ct = default)
    {
        details.Summary = "List the log";
        ContentAdministrationService.CheckPage(page);
        var rows = await context.Logs.AsNoTracking()
            .OrderByDescending(x => x.LogId)
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .ToListAsync(ct);
        return new
        {
            logs = rows.Select(x => new
            {
                date = McpText.ShowDate(x.LogDate),
                untrusted = new
                {
                    action = McpText.Cut(McpText.HideAddresses(x.LogAction)),
                    userName = McpText.Cut(McpText.HideAddress(x.LogUserName))
                }
            }),
            page,
            pageSize = PageSize,
            total = await context.Logs.CountAsync(ct)
        };
    }

    [McpServerTool(Name = "request_clear_logs", Title = "Ask to empty the log", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator to empty the log of the site. The record of what assistants did stays. Changes nothing until the request is approved on the website.")]
    public Task<object> RequestClearLogs(
        [Description("Why, in 1 to 500 characters. The administrator sees it.")] string reason,
        CancellationToken ct = default) =>
        requests.AskAsync("clear_logs", new { }, reason, ct);
}
