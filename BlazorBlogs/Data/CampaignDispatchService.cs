using BlazorBlogs.Classes;
using BlazorBlogs.Data.Models;
using BlazorBlogs.Mcp;
using BlazorBlogs.Mcp.Requests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BlazorBlogs.Data;

/// <param name="Remaining">Who would still get an email under this approval.</param>
/// <param name="StoppedBecause">"batch_full", "time", "mail_errors", "disconnected", "approval_ended", or null when finished.</param>
public sealed record CampaignBatchResult(int Sent, int Failed, int Remaining, bool Finished, string StoppedBecause);

/// <param name="Stuck">The site stopped while it sent these. Nobody knows whether they arrived, so they get no second email.</param>
public sealed record CampaignDetails(
    int CampaignId,
    int NewsletterId,
    string Name,
    DateTime CreatedOn,
    int Sent,
    int Failed,
    int Stuck,
    int Remaining);

/// <summary>The text of a campaign. A campaign keeps no copy, so the newsletter may have changed.</summary>
public sealed record CampaignContent(NewslettersCampain Campaign, string Subject, string ContentHtml)
{
    public string Hash => RequestPreview.HashOf(Subject, ContentHtml);
}

/// <summary>Campaigns for the assistant tools: create, count, test and send in small batches.</summary>
public sealed class CampaignDispatchService(
    CampaignSendRegistry registry,
    CampaignSender sender,
    NewsletterSubscriptionService subscriptions,
    BlogsService blogs,
    GeneralSettingsService settings,
    BlazorBlogsContext context,
    TimeProvider time,
    IOptionsMonitor<McpOptions> options)
{
    public const string BatchFull = "batch_full";
    public const string TimeIsUp = "time";
    public const string MailErrors = "mail_errors";
    public const string Disconnected = "disconnected";
    public const string ApprovalEnded = "approval_ended";

    public const int MaxListed = 50;
    private const int MaxFailuresInARow = 3;

    /// <summary>Creates a campaign and sends nothing.</summary>
    /// <returns>The id of the campaign.</returns>
    public async Task<int> CreateCampaignAsync(int newsletterId, CancellationToken ct)
    {
        if (!await context.Newsletters.AnyAsync(x => x.Id == newsletterId, ct))
            throw new KeyNotFoundException($"There is no newsletter {newsletterId}.");

        // Like BlogsService.CreateCampainsAsync, which does not return the id
        var now = time.GetLocalNow().DateTime;
        var campaign = new NewslettersCampain
        {
            NewsletterId = newsletterId,
            NewsletterCampainName = $"{now.ToShortDateString()} - {now.ToShortTimeString()}",
            Created = now
        };
        context.NewslettersCampain.Add(campaign);
        await context.SaveChangesAsync(ct);
        return campaign.Id;
    }

    public async Task<CampaignDetails> GetAsync(int campaignId, CancellationToken ct) =>
        (await CountAsync(await context.NewslettersCampain.AsNoTracking().Where(x => x.Id == campaignId).ToListAsync(ct), ct))
            .SingleOrDefault()
        ?? throw new KeyNotFoundException($"There is no campaign {campaignId}.");

    /// <summary>The newest campaigns of a newsletter.</summary>
    public async Task<IReadOnlyList<CampaignDetails>> ListAsync(int newsletterId, CancellationToken ct)
    {
        if (!await context.Newsletters.AnyAsync(x => x.Id == newsletterId, ct))
            throw new KeyNotFoundException($"There is no newsletter {newsletterId}.");
        return await CountAsync(
            await context.NewslettersCampain.AsNoTracking()
                .Where(x => x.NewsletterId == newsletterId)
                .OrderByDescending(x => x.Id)
                .Take(MaxListed)
                .ToListAsync(ct),
            ct);
    }

    public async Task<CampaignContent> GetContentAsync(int campaignId, CancellationToken ct)
    {
        var campaign = await context.NewslettersCampain.AsNoTracking().SingleOrDefaultAsync(x => x.Id == campaignId, ct)
            ?? throw new KeyNotFoundException($"There is no campaign {campaignId}.");
        var newsletter = await context.Newsletters.AsNoTracking().SingleOrDefaultAsync(x => x.Id == campaign.NewsletterId, ct)
            ?? throw new KeyNotFoundException($"The newsletter of campaign {campaignId} no longer exists.");
        return new CampaignContent(campaign, newsletter.NewsletterTitle, newsletter.NewsletterContent);
    }

    /// <summary>Checks the switch of the newsletter and the email settings.</summary>
    public async Task<(GeneralSettings Settings, string SiteUrl)> CheckReadyAsync()
    {
        var current = await settings.GetGeneralSettingsAsync();
        if (!current.NewsletterEnabled)
            throw new McpToolException(
                McpErrors.NewsletterOff,
                "The newsletter is turned off. An administrator can turn it on on the Settings page.");
        return (current, EmailRequirements.CheckMailServerAndGetSiteUrl(current));
    }

    /// <summary>Sends one email to the sender address of the site.</summary>
    /// <param name="userId">Whose subscription the link in the email manages.</param>
    /// <param name="beforeSend">Gets the content and the recipient. If it throws, nothing is sent.</param>
    public async Task<CampaignSendResult> SendTestAsync(
        int campaignId,
        string userId,
        Action<CampaignContent, string> beforeSend,
        CancellationToken ct)
    {
        var content = await GetContentAsync(campaignId, ct);
        var (current, siteUrl) = await CheckReadyAsync();
        beforeSend(content, current.SMTPFromEmail);
        var token = await subscriptions.EnsureTokenAsync(userId, ct);
        if (string.IsNullOrWhiteSpace(token))
            return new CampaignSendResult(false, "The newsletter token of the administrator could not be loaded.");

        return await blogs.SendNewslettersCampainEmailAsync(
            new NewsletterRecipient(userId, current.SMTPFromEmail, token),
            content.Campaign,
            content.Subject,
            content.ContentHtml,
            await sender.LoadImagesAsync(content.ContentHtml, siteUrl, ct),
            current.SMTPFromEmail,
            siteUrl,
            logCampaign: false,
            // An email that has left must not be reported as an error
            CancellationToken.None);
    }

    /// <summary>
    /// Sends to the next subscribers. Everybody gets one try for each approval, so an
    /// address that always fails does not block the others.
    /// </summary>
    /// <param name="contentHash">The text that was approved.</param>
    /// <param name="lastLogId">The newest log entry at the time of the approval.</param>
    /// <param name="isStillApproved">Asked before each email, so that cancelling also stops a batch that runs.</param>
    /// <param name="saveProgress">
    /// Called before another batch of this campaign can start, so that two batches never add
    /// to the same old numbers.
    /// </param>
    public async Task<CampaignBatchResult> SendBatchAsync(
        int campaignId,
        string contentHash,
        int lastLogId,
        int maxRecipients,
        Func<Task<bool>> isStillApproved,
        Func<CampaignBatchResult, Task> saveProgress,
        CancellationToken ct)
    {
        var content = await GetContentAsync(campaignId, ct);
        if (content.Hash != contentHash)
            throw new McpToolException(
                McpErrors.NeedsApproval,
                "The newsletter was changed after the approval. Ask for a new approval with request_campaign_send.");
        var (current, siteUrl) = await CheckReadyAsync();

        // The website uses the same lock
        using var lease = registry.TryBegin(campaignId)
            ?? throw new McpToolException(
                McpErrors.Busy,
                "This campaign is being sent right now. Try again in a few minutes.");

        var failedBefore = await subscriptions.GetFailedSinceAsync(campaignId, 0, ct);
        var recipients = (await GetRecipientsAsync(campaignId, lastLogId, ct))
            .OrderBy(x => failedBefore.Contains(x.Email))
            .ToList();
        var batch = recipients.Take(Math.Min(maxRecipients, options.CurrentValue.CampaignBatchSize)).ToList();

        var started = time.GetTimestamp();
        var longest = TimeSpan.FromSeconds(options.CurrentValue.CampaignBatchSeconds);
        var sent = 0;
        var failed = 0;
        var failuresInARow = 0;
        string stopped = null;

        var summary = await sender.SendAsync(
            content.Campaign,
            batch,
            content.Subject,
            content.ContentHtml,
            current.SMTPFromEmail,
            siteUrl,
            (sentNow, failedNow) =>
            {
                failuresInARow = sentNow > sent ? 0 : failuresInARow + failedNow - failed;
                (sent, failed) = (sentNow, failedNow);
                return Task.CompletedTask;
            },
            // An email that has left is always recorded, also if the assistant is gone
            CancellationToken.None,
            async () => (stopped = await GetStopReasonAsync()) is not null);

        var remaining = (await GetRecipientsAsync(campaignId, lastLogId, CancellationToken.None)).Count;
        var result = new CampaignBatchResult(
            summary.Sent,
            summary.Failed,
            remaining,
            remaining == 0,
            remaining == 0 ? null : stopped ?? (failuresInARow >= MaxFailuresInARow ? MailErrors : BatchFull));
        await saveProgress(result);
        return result;

        async Task<string> GetStopReasonAsync() =>
            failuresInARow >= MaxFailuresInARow ? MailErrors
            : ct.IsCancellationRequested ? Disconnected
            : time.GetElapsedTime(started) >= longest ? TimeIsUp
            : await isStillApproved() ? null
            : ApprovalEnded;
    }

    private async Task<List<NewsletterRecipient>> GetRecipientsAsync(int campaignId, int lastLogId, CancellationToken ct)
    {
        var triedNow = await subscriptions.GetFailedSinceAsync(campaignId, lastLogId, ct);
        return (await subscriptions.GetRecipientsAsync(campaignId, ct))
            .Where(x => !triedNow.Contains(x.Email))
            .ToList();
    }

    // NewsletterSubscriptionService.GetRecipientsAsync is not used here: it also creates the
    // missing tokens of the subscribers, and counting must not change anything
    private async Task<IReadOnlyList<CampaignDetails>> CountAsync(List<NewslettersCampain> campaigns, CancellationToken ct)
    {
        if (campaigns.Count == 0)
            return [];

        var subscribers = (await context.AspNetUsers.AsNoTracking()
                .Where(x => x.NewsletterSubscriber == true && x.EmailConfirmed && x.Email != null && x.Email != "")
                .Select(x => x.Email)
                .ToListAsync(ct))
            .Select(x => x.Trim())
            .ToList();

        var result = new List<CampaignDetails>();
        foreach (var campaign in campaigns)
        {
            var logs = await context.NewslettersLogs.AsNoTracking()
                .Where(x => x.NewsletterCampainId == campaign.Id && x.UserName != null)
                .Select(x => new { x.LogType, x.UserName })
                .ToListAsync(ct);
            HashSet<string> Find(Func<string, bool> type) =>
                logs.Where(x => type(x.LogType)).Select(x => x.UserName.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var sent = Find(x => x == "Email Sent");
            var stuck = Find(x => x == "Email Sending");
            stuck.ExceptWith(sent);
            var failed = Find(x => x.StartsWith("Error", StringComparison.Ordinal));
            failed.ExceptWith(sent);
            failed.ExceptWith(stuck);

            result.Add(new CampaignDetails(
                campaign.Id,
                campaign.NewsletterId,
                campaign.NewsletterCampainName,
                campaign.Created,
                sent.Count,
                failed.Count,
                stuck.Count,
                subscribers.Count(x => !sent.Contains(x) && !stuck.Contains(x))));
        }

        return result;
    }
}
