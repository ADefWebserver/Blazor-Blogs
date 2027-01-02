using System.ComponentModel;
using BlazorBlogs.Data;
using BlazorBlogs.Mcp.Requests;
using ModelContextProtocol.Server;

namespace BlazorBlogs.Mcp.Tools;

[McpServerToolType]
public sealed class NewsletterTools(
    McpCallerAccessor callers,
    ContentAdministrationService content,
    McpRequestSender requests,
    McpAuditService audit,
    McpAuditDetails details,
    TimeProvider time)
{
    [McpServerTool(Name = "list_newsletters", Title = "List newsletters", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read)]
    [Description("Lists newsletters, the newest first, 20 a page, without their content.")]
    public async Task<object> ListNewsletters(
        [Description("The page, from 1.")] int page = 1,
        CancellationToken ct = default)
    {
        var newsletters = await content.ListNewslettersAsync(page, ct);
        return new
        {
            newsletters = newsletters.Items.Select(x => new
            {
                newsletterId = x.NewsletterId,
                title = McpText.Cut(x.Title),
                date = McpText.ShowDate(x.Date)
            }),
            page = newsletters.Page,
            pageSize = newsletters.PageSize,
            total = newsletters.Total
        };
    }

    [McpServerTool(Name = "get_newsletter", Title = "Get a newsletter", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read)]
    [Description("Returns a newsletter with its HTML and its version. Long content comes in parts of up to 30,000 characters: call again with offset = nextOffset until there is no nextOffset, and check that the version stays the same.")]
    public async Task<object> GetNewsletter(
        [Description("The id of the newsletter.")] int newsletterId,
        [Description("Where the part of the content starts. Use nextOffset of the last answer.")] int offset = 0,
        CancellationToken ct = default)
    {
        var newsletter = await content.GetNewsletterAsync(newsletterId, ct);
        var part = McpText.GetPart(newsletter.ContentHtml, offset);
        return new
        {
            newsletterId,
            title = newsletter.Title,
            date = McpText.ShowDate(newsletter.Date),
            version = newsletter.Version,
            contentHtml = part.Text,
            offset,
            nextOffset = part.NextOffset,
            totalChars = part.TotalChars
        };
    }

    [McpServerTool(Name = "create_newsletter", Title = "Create a newsletter", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Write)]
    [Description("Creates a newsletter and sends nothing. To send it: create_campaign, request_campaign_send, then send_campaign_batch after the approval.")]
    public async Task<object> CreateNewsletter(
        [Description("The title, 1 to 500 characters of plain text. It is the subject of the email.")] string title,
        [Description("The content as HTML. Images of this site, such as uploads/trip/beach.png, are sent inside the email.")] string contentHtml,
        [Description("The date, for example 2027-01-31T09:30:00. Without an offset it is the time of the server. The default is now.")] string date = null,
        CancellationToken ct = default)
    {
        details.Summary = "Create a newsletter";
        var newsletter = await content.CreateNewsletterAsync(
            new NewsletterPatch(title, contentHtml, null, McpText.ReadDate(date, time)),
            ct);
        details.TargetId = newsletter.NewsletterId.ToString();
        details.Summary = $"Create newsletter {newsletter.NewsletterId}";
        return ToResult(newsletter);
    }

    [McpServerTool(Name = "update_newsletter", Title = "Update a newsletter", ReadOnly = false, Destructive = true)]
    [McpToolInfo(McpToolKind.Write)]
    [Description("Changes a newsletter. Send only the fields that change. An approval to send a campaign of this newsletter ends when the title or the content changes.")]
    public async Task<object> UpdateNewsletter(
        [Description("The id of the newsletter.")] int newsletterId,
        [Description("The version from get_newsletter.")] string version,
        [Description("The new title.")] string title = null,
        [Description("The whole new content as HTML. Not together with contentEdits.")] string contentHtml = null,
        [Description("Pieces of the stored HTML to replace, in this order.")] TextEdit[] contentEdits = null,
        [Description("The new date, for example 2027-01-31T09:30:00. Without an offset it is the time of the server.")] string date = null,
        CancellationToken ct = default)
    {
        var caller = await callers.GetAsync();
        details.TargetId = newsletterId.ToString();
        details.Summary = $"Update newsletter {newsletterId}";
        var newsletter = await content.UpdateNewsletterAsync(
            newsletterId,
            version,
            new NewsletterPatch(title, contentHtml, contentEdits, McpText.ReadDate(date, time)),
            async old =>
            {
                details.Before = new { old.Title, old.Date, old.ContentHtml };
                await audit.SaveBeforeAsync(McpAuditSubject.From(caller), "update_newsletter", details, ct);
            },
            ct);
        return ToResult(newsletter);
    }

    [McpServerTool(Name = "request_delete_newsletter", Title = "Ask to delete a newsletter", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator to delete a newsletter with its campaigns and their send records. Changes nothing until the request is approved on the website.")]
    public Task<object> RequestDeleteNewsletter(
        [Description("The id of the newsletter.")] int newsletterId,
        [Description("Why, in 1 to 500 characters. The administrator sees it.")] string reason,
        CancellationToken ct = default) =>
        requests.AskAsync("delete_newsletter", new { newsletterId }, reason, ct);

    private static object ToResult(NewsletterDetails newsletter) => new
    {
        newsletterId = newsletter.NewsletterId,
        title = newsletter.Title,
        date = McpText.ShowDate(newsletter.Date),
        version = newsletter.Version
    };
}
