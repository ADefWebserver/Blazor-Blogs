using BlazorBlogs.Classes;
using BlazorBlogs.Data;
using Microsoft.EntityFrameworkCore;

namespace BlazorBlogs.Mcp.Requests.Actions;

public sealed class DeleteNewsletterAction(
    ContentAdministrationService content,
    BlazorBlogsContext context,
    CampaignSendRegistry registry,
    McpAuditDetails details)
    : McpRequestAction<DeleteNewsletterAction.Arguments>
{
    public sealed record Arguments(int NewsletterId);

    protected override async Task<RequestPreview> PreviewAsync(Arguments arguments, CancellationToken ct)
    {
        var newsletter = await content.GetNewsletterAsync(arguments.NewsletterId, ct);
        var campaigns = await GetCampaignIdsAsync(newsletter.NewsletterId, ct);
        return new RequestPreview(
            $"Delete newsletter {newsletter.NewsletterId} \"{McpText.Cut(newsletter.Title)}\"",
            newsletter.NewsletterId.ToString(),
            [
                new("Title", newsletter.Title, null),
                new("Date", McpText.ShowDate(newsletter.Date), null),
                new("Campaigns", campaigns.Count.ToString(), null),
                new("Content (HTML)", newsletter.ContentHtml, null)
            ],
            [campaigns.Count == 0
                ? "This cannot be undone."
                : $"Its {campaigns.Count} campaigns and their send records are deleted too. This cannot be undone."],
            RequestPreview.HashOf(newsletter.Version, campaigns.Count));
    }

    protected override async Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext runContext, CancellationToken ct)
    {
        var old = await content.GetNewsletterAsync(arguments.NewsletterId, ct);
        details.Summary = $"Delete newsletter {old.NewsletterId}";
        details.Before = new { old.Title, old.Date, old.ContentHtml };

        // Nobody can start to send one of its campaigns until the newsletter is gone
        var leases = new List<IDisposable>();
        try
        {
            foreach (var campaignId in await GetCampaignIdsAsync(old.NewsletterId, ct))
                leases.Add(registry.TryBegin(campaignId)
                    ?? throw new McpToolException(McpErrors.Busy, "A campaign of this newsletter is being sent right now."));

            if (!await content.DeleteNewsletterAsync(old.NewsletterId, ct))
                throw new KeyNotFoundException($"There is no newsletter {old.NewsletterId}.");
        }
        finally
        {
            foreach (var lease in leases)
                lease.Dispose();
        }

        return new RequestOutcome(new { deletedNewsletterId = old.NewsletterId });
    }

    private Task<List<int>> GetCampaignIdsAsync(int newsletterId, CancellationToken ct) =>
        context.NewslettersCampain.Where(x => x.NewsletterId == newsletterId).Select(x => x.Id).ToListAsync(ct);
}
