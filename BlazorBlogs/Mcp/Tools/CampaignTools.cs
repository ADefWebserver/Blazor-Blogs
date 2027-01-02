using System.ComponentModel;
using BlazorBlogs.Data;
using BlazorBlogs.Mcp.Requests;
using ModelContextProtocol.Server;

namespace BlazorBlogs.Mcp.Tools;

[McpServerToolType]
public sealed class CampaignTools(
    McpCallerAccessor callers,
    CampaignDispatchService campaigns,
    McpRequestService requestService,
    McpRequestSender requests,
    McpAuditDetails details)
{
    [McpServerTool(Name = "list_campaigns", Title = "List campaigns", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read)]
    [Description("Lists the 50 newest campaigns of a newsletter with the number of emails sent and remaining. A campaign sends a newsletter to all subscribers once.")]
    public async Task<object> ListCampaigns(
        [Description("The id of the newsletter.")] int newsletterId,
        CancellationToken ct = default) =>
        new { newsletterId, campaigns = (await campaigns.ListAsync(newsletterId, ct)).Select(ToResult) };

    [McpServerTool(Name = "get_campaign", Title = "Get a campaign", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read)]
    [Description("Returns how many emails of a campaign were sent, failed, are stuck (the site stopped while it sent them) and remain. Never returns addresses.")]
    public async Task<object> GetCampaign(
        [Description("The id of the campaign.")] int campaignId,
        CancellationToken ct = default) =>
        ToResult(await campaigns.GetAsync(campaignId, ct));

    [McpServerTool(Name = "create_campaign", Title = "Create a campaign", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Write)]
    [Description("Creates a campaign for a newsletter and sends nothing. To send it, call request_campaign_send.")]
    public async Task<object> CreateCampaign(
        [Description("The id of the newsletter.")] int newsletterId,
        CancellationToken ct = default)
    {
        details.Summary = $"Create a campaign of newsletter {newsletterId}";
        var campaignId = await campaigns.CreateCampaignAsync(newsletterId, ct);
        details.TargetId = campaignId.ToString();
        details.Summary = $"Create campaign {campaignId} of newsletter {newsletterId}";
        return ToResult(await campaigns.GetAsync(campaignId, CancellationToken.None));
    }

    [McpServerTool(Name = "request_campaign_test", Title = "Ask to send a test email of a campaign", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator to send one test email of a campaign to the sender address of the site. Sends nothing until the request is approved on the website.")]
    public Task<object> RequestCampaignTest(
        [Description("The id of the campaign.")] int campaignId,
        [Description("Why, in 1 to 500 characters. The administrator sees it.")] string reason,
        CancellationToken ct = default) =>
        requests.AskAsync("campaign_test", new { campaignId }, reason, ct);

    [McpServerTool(Name = "request_campaign_send", Title = "Ask to send a campaign", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator for the approval to send a campaign to all remaining subscribers. The approval sends nothing: when get_request says Approved, call send_campaign_batch until it is finished.")]
    public Task<object> RequestCampaignSend(
        [Description("The id of the campaign.")] int campaignId,
        [Description("Why, in 1 to 500 characters. The administrator sees it.")] string reason,
        CancellationToken ct = default) =>
        requests.AskAsync(McpRequestService.CampaignSend, new { campaignId }, reason, ct);

    [McpServerTool(Name = "send_campaign_batch", Title = "Send the next emails of a campaign", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Write)]
    [Description("Sends an approved campaign to the next subscribers, which takes up to a minute. Call it again until finished is true. If stoppedBecause is mail_errors, stop and ask the user to check the email settings. If it is approval_ended, stop.")]
    public async Task<object> SendCampaignBatch(
        [Description("The id of the campaign.")] int campaignId,
        [Description("How many emails at most, from 1 to 20.")] int maxRecipients = 20,
        CancellationToken ct = default)
    {
        details.TargetId = campaignId.ToString();
        details.Summary = $"Send campaign {campaignId}";
        if (maxRecipients is < 1 or > 20)
            throw new McpToolException(
                McpErrors.ValidationFailed,
                "maxRecipients must be between 1 and 20.",
                new { fields = new[] { "maxRecipients" } });

        var caller = await callers.GetAsync();
        // Says "not found" for an unknown campaign, which needs no approval
        var content = await campaigns.GetContentAsync(campaignId, ct);
        var approval = await requestService.GetCampaignApprovalAsync(campaignId, content.Hash, caller.UserId, ct)
            ?? throw new McpToolException(
                McpErrors.NeedsApproval,
                "Nobody has approved this campaign, or the approval has ended. Call request_campaign_send first.");

        var batch = await campaigns.SendBatchAsync(
            campaignId,
            approval.Progress.ContentHash,
            approval.Progress.LastLogId,
            maxRecipients,
            () => requestService.IsCampaignApprovedAsync(approval.RequestId, caller.TokenId, CancellationToken.None),
            result => requestService.SaveCampaignProgressAsync(approval.RequestId, result, CancellationToken.None),
            ct);
        details.Summary = $"Send campaign {campaignId}: {batch.Sent} sent, {batch.Failed} failed, {batch.Remaining} remain";
        return new
        {
            sent = batch.Sent,
            failed = batch.Failed,
            remaining = batch.Remaining,
            finished = batch.Finished,
            stoppedBecause = batch.StoppedBecause,
            next = batch.Finished ? null
                : batch.StoppedBecause switch
                {
                    CampaignDispatchService.MailErrors =>
                        "Stop. The mail server refuses emails. Ask the user to check the email settings on the Settings page.",
                    CampaignDispatchService.ApprovalEnded =>
                        "Stop. The approval was cancelled or has ended. Ask the user before you ask for a new one.",
                    _ => "Call send_campaign_batch again."
                }
        };
    }

    private static object ToResult(CampaignDetails campaign) => new
    {
        campaignId = campaign.CampaignId,
        newsletterId = campaign.NewsletterId,
        name = campaign.Name,
        created = McpText.ShowDate(campaign.CreatedOn),
        sent = campaign.Sent,
        failed = campaign.Failed,
        stuck = campaign.Stuck,
        remaining = campaign.Remaining
    };
}
