using BlazorBlogs.Data;

namespace BlazorBlogs.Mcp.Requests.Actions;

public sealed record CampaignArguments(int CampaignId);

public sealed class CampaignTestAction(CampaignDispatchService campaigns, McpAuditDetails details)
    : McpRequestAction<CampaignArguments>
{
    protected override async Task<RequestPreview> PreviewAsync(CampaignArguments arguments, CancellationToken ct)
    {
        var content = await campaigns.GetContentAsync(arguments.CampaignId, ct);
        var (settings, _) = await campaigns.CheckReadyAsync();
        return new RequestPreview(
            $"Send a test email of campaign {arguments.CampaignId} \"{McpText.Cut(content.Subject)}\"",
            arguments.CampaignId.ToString(),
            [
                new("Subject", content.Subject, null),
                new("Recipient", settings.SMTPFromEmail, null),
                new("Content (HTML)", content.ContentHtml, null)
            ],
            ["One email is sent to the sender address of this site."],
            GetState(content, settings.SMTPFromEmail));
    }

    protected override async Task<RequestOutcome> RunAsync(CampaignArguments arguments, RequestRunContext context, CancellationToken ct)
    {
        details.Summary = $"Test email of campaign {arguments.CampaignId}";
        // The email has a link to the subscription of the approver, as on the website
        var result = await campaigns.SendTestAsync(
            arguments.CampaignId,
            context.ApproverUserId,
            (content, recipient) => context.CheckState(GetState(content, recipient)),
            ct);
        return result.Succeeded
            ? new RequestOutcome(new { emailsSent = 1 })
            : throw new McpToolException(McpErrors.Unavailable, $"The email could not be sent. {result.Error}");
    }

    private static string GetState(CampaignContent content, string recipient) =>
        RequestPreview.HashOf(content.Hash, recipient);
}

/// <summary>
/// Approves a campaign and sends nothing. The tool send_campaign_batch sends, because all
/// emails together would take longer than one request may last.
/// </summary>
public sealed class CampaignSendAction(
    CampaignDispatchService campaigns,
    NewsletterSubscriptionService subscriptions,
    McpAuditDetails details)
    : McpRequestAction<CampaignArguments>
{
    protected override async Task<RequestPreview> PreviewAsync(CampaignArguments arguments, CancellationToken ct)
    {
        var content = await campaigns.GetContentAsync(arguments.CampaignId, ct);
        var (settings, siteUrl) = await campaigns.CheckReadyAsync();
        var campaign = await campaigns.GetAsync(arguments.CampaignId, ct);
        if (campaign.Remaining == 0)
            throw new McpToolException(McpErrors.Conflict, "Every subscriber already has this campaign.");

        var warnings = new List<string> { $"{(campaign.Remaining == 1 ? "One person gets" : $"{campaign.Remaining} people get")} an email. This cannot be undone." };
        if (new Uri(siteUrl).IsLoopback)
            warnings.Add("The configured site address uses localhost, so the links in the email will not work for the recipients.");
        return new RequestPreview(
            $"Send campaign {arguments.CampaignId} \"{McpText.Cut(content.Subject)}\" to {campaign.Remaining} {(campaign.Remaining == 1 ? "subscriber" : "subscribers")}",
            arguments.CampaignId.ToString(),
            [
                new("Subject", content.Subject, null),
                new("Recipients", campaign.Remaining.ToString(), null),
                new("Already sent", campaign.Sent.ToString(), null),
                new("Sender", settings.SMTPFromEmail, null),
                new("Content (HTML)", content.ContentHtml, null)
            ],
            warnings,
            content.Hash);
    }

    protected override async Task<RequestOutcome> RunAsync(CampaignArguments arguments, RequestRunContext context, CancellationToken ct)
    {
        details.Summary = $"Allow sending campaign {arguments.CampaignId}";
        var lastLogId = await subscriptions.GetLastLogIdAsync(arguments.CampaignId, ct);
        // The fingerprint of the text that was approved, not of the one that is stored now.
        // Each batch compares it with the stored text.
        return new RequestOutcome(new CampaignProgress(context.StateHash, lastLogId, 0, 0, 0), KeepApproved: true);
    }
}
