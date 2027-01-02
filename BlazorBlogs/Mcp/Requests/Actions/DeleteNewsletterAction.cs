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
            GetState(newsletter, campaigns));
    }

    protected override async Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext runContext, CancellationToken ct)
    {
        details.Summary = $"Delete newsletter {arguments.NewsletterId}";

        // Nobody can start to send one of its campaigns until the newsletter is gone. The check
        // can run twice, so a campaign that is already held is skipped.
        var leases = new Dictionary<int, IDisposable>();
        try
        {
            var old = await content.DeleteNewsletterAsync(
                arguments.NewsletterId,
                async newsletter =>
                {
                    var campaigns = await GetCampaignIdsAsync(newsletter.NewsletterId, ct);
                    runContext.CheckState(GetState(newsletter, campaigns));
                    foreach (var campaignId in campaigns.Where(x => !leases.ContainsKey(x)))
                        leases[campaignId] = registry.TryBegin(campaignId)
                            ?? throw new McpToolException(McpErrors.Busy, "A campaign of this newsletter is being sent right now.");
                },
                ct);
            details.Before = new { old.Title, old.Date, old.ContentHtml };
            return new RequestOutcome(new { deletedNewsletterId = old.NewsletterId });
        }
        finally
        {
            foreach (var lease in leases.Values)
                lease.Dispose();
        }
    }

    private static string GetState(NewsletterDetails newsletter, IReadOnlyList<int> campaigns) =>
        RequestPreview.HashOf(newsletter.Version, campaigns);

    private Task<List<int>> GetCampaignIdsAsync(int newsletterId, CancellationToken ct) =>
        context.NewslettersCampain
            .Where(x => x.NewsletterId == newsletterId)
            .Select(x => x.Id)
            .OrderBy(x => x)
            .ToListAsync(ct);
}
