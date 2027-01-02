using System.Diagnostics;
using System.Text.Json;
using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BlazorBlogs.Mcp.Requests;

/// <param name="Changes">Null in lists, like <paramref name="Warnings"/>.</param>
/// <param name="Interrupted">The site stopped while the action ran. Nobody knows the result.</param>
public sealed record McpRequestInfo(
    Guid RequestId,
    string Action,
    string TargetId,
    string Status,
    string Summary,
    string Reason,
    string RequestedBy,
    string TokenName,
    IReadOnlyList<RequestChange> Changes,
    IReadOnlyList<string> Warnings,
    DateTime CreatedUtc,
    DateTime ExpiresUtc,
    string DecidedBy,
    DateTime? DecidedUtc,
    DateTime? FinishedUtc,
    string ResultJson,
    string Error,
    bool Interrupted);

/// <summary>What an approved campaign has done so far.</summary>
/// <param name="ContentHash">The approved text.</param>
/// <param name="LastLogId">Later errors belong to this approval.</param>
/// <param name="EmptyMailErrorBatches">How many batches in a row sent nothing, because the mail server does not work.</param>
public sealed record CampaignProgress(string ContentHash, int LastLogId, int Sent, int Failed, int EmptyMailErrorBatches);

public sealed record CampaignApproval(Guid RequestId, CampaignProgress Progress);

/// <summary>
/// Requests of assistants: create, decide and run. Every method uses its own scope, and an
/// action runs in another one, so that a failed action cannot block saving its outcome.
/// </summary>
public sealed class McpRequestService(
    IServiceScopeFactory scopes,
    McpAuditService audit,
    McpPeople people,
    RecordLocks locks,
    TimeProvider time,
    IOptionsMonitor<McpOptions> options,
    ILogger<McpRequestService> logger)
{
    public const int PageSize = 20;
    public const int MaxReasonLength = 500;
    public const string CampaignSend = "campaign_send";
    private const int MaxValueLength = 4000;
    private const string CreateLock = "mcp-requests";

    private static readonly TimeSpan LongestRun = TimeSpan.FromMinutes(10);

    private sealed record StoredPreview(IReadOnlyList<RequestChange> Changes, IReadOnlyList<string> Warnings);

    /// <summary>
    /// Stores a request and changes nothing else. The same request again returns the one
    /// that already waits.
    /// </summary>
    public async Task<McpRequestInfo> CreateAsync(
        McpCaller caller,
        string action,
        object arguments,
        string reason,
        CancellationToken ct)
    {
        reason = reason?.Trim() ?? "";
        if (reason.Length is 0 or > MaxReasonLength)
            throw new McpToolException(
                McpErrors.ValidationFailed,
                $"reason must have 1 to {MaxReasonLength} characters. The administrator sees it.",
                new { fields = new[] { "reason" } });

        var values = McpJson.ToElement(arguments);
        RequestPreview preview;
        await using (var actionScope = scopes.CreateAsyncScope())
            preview = await GetAction(actionScope, action).PreviewAsync(values, ct);

        return await locks.RunAsync(
            CreateLock,
            async () =>
            {
                await using var scope = scopes.CreateAsyncScope();
                var context = GetContext(scope);
                var now = Now;
                var hash = McpJson.Hash(values);

                // A request for an older state is not the same: it can only become "Stale", and
                // an approved campaign with another text sends nothing.
                var same = context.McpRequests.AsNoTracking()
                    .Where(x => x.Action == action && x.ArgumentsHash == hash && x.StateHash == preview.StateHash);
                // A campaign has one open request for all administrators
                var open = action == CampaignSend
                    ? await same
                        .Where(x => x.Status == McpStatus.Running && x.DecidedUtc > now - LongestRun
                            || (x.Status == McpStatus.Waiting || x.Status == McpStatus.Approved) && x.ExpiresUtc > now)
                        .OrderBy(x => x.CreatedUtc)
                        .FirstOrDefaultAsync(ct)
                    : await same
                        .Where(x => x.RequestedByUserId == caller.UserId)
                        .Where(x => x.Status == McpStatus.Waiting && x.ExpiresUtc > now)
                        .FirstOrDefaultAsync(ct);
                // The other tools of this caller could neither read nor use that request
                if (open is not null && open.RequestedByUserId != caller.UserId)
                    throw new McpToolException(
                        McpErrors.Conflict,
                        "Another administrator has already asked to send this campaign. The request is on the Assistants page of the website.");
                if (open is not null)
                    return ToInfo(open, true);

                if (await context.McpRequests.CountAsync(x => x.Status == McpStatus.Waiting && x.ExpiresUtc > now, ct)
                    >= options.CurrentValue.MaxWaitingRequests)
                    throw new McpToolException(
                        McpErrors.TooManyWaiting,
                        "Too many requests are waiting. Ask the user to decide about them on the Assistants page of the website.");

                var row = new McpRequest
                {
                    RequestId = Guid.NewGuid(),
                    TokenId = caller.TokenId,
                    TokenName = caller.TokenName,
                    RequestedByUserId = caller.UserId,
                    RequestedBy = caller.UserName,
                    Action = action,
                    ArgumentsJson = McpJson.Serialize(values),
                    ArgumentsHash = hash,
                    TargetId = preview.TargetId,
                    Summary = McpText.Cut(preview.Summary, 490),
                    PreviewJson = McpJson.Serialize(new StoredPreview(
                        preview.Changes.Select(x => x with { Before = CutValue(x.Before), After = CutValue(x.After) }).ToList(),
                        preview.Warnings)),
                    StateHash = preview.StateHash,
                    Reason = reason,
                    Status = McpStatus.Waiting,
                    CreatedUtc = now,
                    ExpiresUtc = now.AddHours(options.CurrentValue.ApprovalHours)
                };
                context.McpRequests.Add(row);
                await context.SaveChangesAsync(ct);
                return ToInfo(row, true);
            },
            ct);
    }

    /// <param name="onlyUserId">Null on the website, where every administrator sees all requests.</param>
    /// <returns>Null if there is no such request, or if another user has asked.</returns>
    public async Task<McpRequestInfo> GetAsync(Guid requestId, string onlyUserId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var row = await GetContext(scope).McpRequests.AsNoTracking().SingleOrDefaultAsync(x => x.RequestId == requestId, ct);
        return row is null || (onlyUserId is not null && row.RequestedByUserId != onlyUserId) ? null : ToInfo(row, true);
    }

    /// <summary>The newest requests first, without the preview.</summary>
    public async Task<PagedResult<McpRequestInfo>> ListAsync(string status, string onlyUserId, int page, CancellationToken ct)
    {
        ContentAdministrationService.CheckPage(page);
        await using var scope = scopes.CreateAsyncScope();
        var now = Now;
        var rows = GetContext(scope).McpRequests.AsNoTracking();
        if (onlyUserId is not null)
            rows = rows.Where(x => x.RequestedByUserId == onlyUserId);
        if (!string.IsNullOrWhiteSpace(status))
        {
            var known = McpStatus.All.FirstOrDefault(x => x.Equals(status.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new McpToolException(
                    McpErrors.ValidationFailed,
                    "Unknown status.",
                    new { fields = new[] { "status" }, allowed = McpStatus.All });
            rows = known switch
            {
                McpStatus.Expired => rows.Where(x =>
                    (x.Status == McpStatus.Waiting || x.Status == McpStatus.Approved) && x.ExpiresUtc <= now),
                McpStatus.Waiting or McpStatus.Approved => rows.Where(x => x.Status == known && x.ExpiresUtc > now),
                _ => rows.Where(x => x.Status == known)
            };
        }

        var items = await rows
            .OrderByDescending(x => x.CreatedUtc)
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .ToListAsync(ct);
        return new PagedResult<McpRequestInfo>(
            items.Select(x => ToInfo(x, false)).ToList(),
            page,
            PageSize,
            await rows.CountAsync(ct));
    }

    /// <summary>Cancels a waiting request or an approved campaign.</summary>
    /// <returns>False if it does not exist, belongs to another user or is already finished.</returns>
    public async Task<bool> CancelAsync(Guid requestId, string onlyUserId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = GetContext(scope);
        var row = await context.McpRequests.SingleOrDefaultAsync(x => x.RequestId == requestId, ct);
        if (row is null
            || (onlyUserId is not null && row.RequestedByUserId != onlyUserId)
            || GetStatus(row) is not (McpStatus.Waiting or McpStatus.Approved))
            return false;

        row.Status = McpStatus.Cancelled;
        row.FinishedUtc = Now;
        return await TrySaveAsync(context, ct);
    }

    /// <summary>Runs the change, if nothing has changed since the preview.</summary>
    /// <returns>The request with its new status. Unchanged if somebody else was faster.</returns>
    public async Task<McpRequestInfo> ApproveAsync(Guid requestId, string approverUserId, string baseUrl, CancellationToken ct)
    {
        var approver = await people.GetApproverAsync(approverUserId, ct);
        await using var scope = scopes.CreateAsyncScope();
        var context = GetContext(scope);
        var row = await FindAsync(context, requestId, ct);
        if (GetStatus(row) != McpStatus.Waiting)
            return ToInfo(row, true);

        if (await people.FindAskerProblemAsync(row.TokenId, row.RequestedByUserId, ct) is string problem)
        {
            row.Status = McpStatus.Cancelled;
            row.FinishedUtc = Now;
            row.Error = problem;
            await TrySaveAsync(context, ct);
            return await GetAsync(requestId, null, ct);
        }

        // Saved first: a second click then finds "Running" and runs nothing
        row.Status = McpStatus.Running;
        row.DecidedBy = approver;
        row.DecidedUtc = Now;
        if (!await TrySaveAsync(context, ct))
            return await GetAsync(requestId, null, ct);

        // From here on closing the browser stops nothing
        var started = Stopwatch.GetTimestamp();
        var details = new McpAuditDetails();
        string outcome;
        try
        {
            await using var actionScope = scopes.CreateAsyncScope();
            details = actionScope.ServiceProvider.GetRequiredService<McpAuditDetails>();
            outcome = await RunActionAsync(
                row,
                GetAction(actionScope, row.Action),
                new RequestRunContext(approverUserId, approver, row.RequestedByUserId, baseUrl, row.StateHash));
        }
        catch (Exception ex)
        {
            var error = McpErrorMapper.Map(ex, row.Action, logger);
            outcome = error.Code;
            // A record that no longer exists is a changed state, not a failed action
            row.Status = error.Code is McpErrors.NotFound or McpErrors.Stale ? McpStatus.Stale : McpStatus.Failed;
            row.Error = McpText.Cut(error.Message, 990);
        }

        if (row.Status != McpStatus.Approved)
            row.FinishedUtc = Now;
        await context.SaveChangesAsync(CancellationToken.None);

        details.TargetId ??= row.TargetId;
        details.Summary = $"{details.Summary ?? $"{row.Action} {row.TargetId}".TrimEnd()}. Approved by {approver}.";
        await audit.FinishAsync(
            new McpAuditSubject(row.TokenId, row.TokenName, row.RequestedBy, null, row.RequestId),
            row.Action,
            details,
            outcome,
            isChange: true,
            (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return ToInfo(row, true);
    }

    public async Task<McpRequestInfo> RejectAsync(Guid requestId, string approverUserId, CancellationToken ct)
    {
        var approver = await people.GetApproverAsync(approverUserId, ct);
        await using var scope = scopes.CreateAsyncScope();
        var context = GetContext(scope);
        var row = await FindAsync(context, requestId, ct);
        if (GetStatus(row) != McpStatus.Waiting)
            return ToInfo(row, true);

        row.Status = McpStatus.Rejected;
        row.DecidedBy = approver;
        row.DecidedUtc = row.FinishedUtc = Now;
        await TrySaveAsync(context, ct);
        return await GetAsync(requestId, null, ct);
    }

    /// <summary>The approval to send a campaign.</summary>
    /// <param name="contentHash">The text as it is now. An approval of this text comes before one of another text.</param>
    /// <returns>Null if the user has none that is still valid.</returns>
    public async Task<CampaignApproval> GetCampaignApprovalAsync(
        int campaignId,
        string contentHash,
        string userId,
        CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = GetContext(scope);
        var now = Now;
        var target = campaignId.ToString();
        var row = await context.McpRequests
            .Where(x => x.Action == CampaignSend
                && x.TargetId == target
                && x.RequestedByUserId == userId
                && x.Status == McpStatus.Approved
                && x.ExpiresUtc > now)
            .OrderByDescending(x => x.StateHash == contentHash)
            .ThenByDescending(x => x.CreatedUtc)
            .FirstOrDefaultAsync(ct);
        if (row is null)
            return null;

        if (await people.FindAskerProblemAsync(row.TokenId, row.RequestedByUserId, ct) is string problem)
        {
            row.Status = McpStatus.Cancelled;
            row.FinishedUtc = now;
            row.Error = problem;
            await TrySaveAsync(context, ct);
            return null;
        }

        return new CampaignApproval(row.RequestId, McpJson.Deserialize<CampaignProgress>(row.ProgressJson));
    }

    /// <summary>
    /// Whether a batch may send its next email, with what the database says now: the approval,
    /// the person who asked, both tokens, and the switch on the Assistants page.
    /// </summary>
    /// <param name="callerTokenId">The token that sends. It can be another one than the one that asked.</param>
    public async Task<bool> IsCampaignApprovedAsync(Guid requestId, Guid callerTokenId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = GetContext(scope);
        var row = await context.McpRequests.AsNoTracking().SingleOrDefaultAsync(x => x.RequestId == requestId, ct);
        if (row is null || GetStatus(row) != McpStatus.Approved)
            return false;

        var enabled = await context.Settings.AsNoTracking()
            .Where(x => x.SettingName == McpServerSetup.EnabledSetting)
            .Select(x => x.SettingValue)
            .FirstOrDefaultAsync(ct);
        return bool.TryParse(enabled, out var on) && on
            && await people.FindAskerProblemAsync(row.TokenId, row.RequestedByUserId, ct) is null
            && (row.TokenId == callerTokenId
                || await people.FindAskerProblemAsync(callerTokenId, row.RequestedByUserId, ct) is null);
    }

    /// <summary>
    /// Adds a batch to an approved campaign, and ends the request if nothing is left to do. The
    /// caller holds the campaign, so no other batch changes the numbers at the same time.
    /// </summary>
    public async Task SaveCampaignProgressAsync(Guid requestId, CampaignBatchResult batch, CancellationToken ct)
    {
        // Somebody can cancel the request at this very moment. The emails are counted anyway.
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            if (await TryAddBatchAsync(requestId, batch, ct))
                return;
        }

        logger.LogWarning("The numbers of a batch could not be added to request {RequestId}.", requestId);
    }

    private async Task<bool> TryAddBatchAsync(Guid requestId, CampaignBatchResult batch, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = GetContext(scope);
        var row = await FindAsync(context, requestId, ct);
        var old = McpJson.Deserialize<CampaignProgress>(row.ProgressJson);
        var progress = old with
        {
            Sent = old.Sent + batch.Sent,
            Failed = old.Failed + batch.Failed,
            EmptyMailErrorBatches = batch is { StoppedBecause: CampaignDispatchService.MailErrors, Sent: 0 }
                ? old.EmptyMailErrorBatches + 1
                : 0
        };
        row.ProgressJson = McpJson.Serialize(progress);

        // Cancelled while the batch ran: the request stays as it is, with the new numbers
        if (row.Status != McpStatus.Approved)
            return await TrySaveAsync(context, ct);

        if (batch.Finished && (progress.Sent > 0 || progress.Failed == 0))
        {
            row.Status = McpStatus.Done;
        }
        else if (batch.Finished || progress.EmptyMailErrorBatches >= 2)
        {
            row.Status = McpStatus.Failed;
            row.Error = progress.Sent == 0
                ? "No email could be sent. Check the email settings, then ask again. Nobody is left out."
                : "The mail server stopped working. Check the email settings, then ask again. Nobody gets the email twice.";
        }

        if (row.Status != McpStatus.Approved)
        {
            row.FinishedUtc = Now;
            row.ResultJson = GetCampaignResult(progress);
        }

        return await TrySaveAsync(context, ct);
    }

    private static string GetCampaignResult(CampaignProgress progress) =>
        McpJson.Serialize(new { sent = progress.Sent, failed = progress.Failed });

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    // Sets the status of the row and returns the outcome for the audit
    private async Task<string> RunActionAsync(McpRequest row, IMcpRequestAction action, RequestRunContext runContext)
    {
        var arguments = McpJson.Deserialize<JsonElement>(row.ArgumentsJson);
        // All checks of the request again. An action that overwrites or deletes something
        // compares the state once more, in the step that saves its change.
        runContext.CheckState((await action.PreviewAsync(arguments, CancellationToken.None)).StateHash);

        var result = await action.RunAsync(arguments, runContext, CancellationToken.None);
        if (result.KeepApproved)
        {
            row.Status = McpStatus.Approved;
            row.ProgressJson = McpJson.Serialize(result.Result);
            row.ExpiresUtc = Now.AddHours(options.CurrentValue.ApprovalHours);
        }
        else
        {
            row.Status = McpStatus.Done;
            row.ResultJson = result.Result is null ? null : McpJson.Serialize(result.Result);
        }

        return McpAuditService.Ok;
    }

    private static async Task<McpRequest> FindAsync(BlazorBlogsContext context, Guid requestId, CancellationToken ct) =>
        await context.McpRequests.SingleOrDefaultAsync(x => x.RequestId == requestId, ct)
            ?? throw new KeyNotFoundException("There is no such request.");

    // False if somebody else has changed the status in the meantime
    private static async Task<bool> TrySaveAsync(BlazorBlogsContext context, CancellationToken ct)
    {
        try
        {
            await context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }

    private static BlazorBlogsContext GetContext(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<BlazorBlogsContext>();

    private static IMcpRequestAction GetAction(AsyncServiceScope scope, string name) =>
        scope.ServiceProvider.GetRequiredKeyedService<IMcpRequestAction>(name);

    private static string CutValue(string value) =>
        value is null || value.Length <= MaxValueLength
            ? value
            : $"{McpText.Cut(value, MaxValueLength)}\n(Cut. The whole text has {value.Length} characters.)";

    // No background job sets "Expired"
    private string GetStatus(McpRequest row) =>
        row.Status is McpStatus.Waiting or McpStatus.Approved && row.ExpiresUtc <= Now ? McpStatus.Expired : row.Status;

    private McpRequestInfo ToInfo(McpRequest row, bool withPreview)
    {
        var preview = withPreview ? McpJson.Deserialize<StoredPreview>(row.PreviewJson) : null;
        // A campaign that was cancelled has sent some emails too
        var result = row.ResultJson ?? (row is { FinishedUtc: not null, ProgressJson: not null }
            ? GetCampaignResult(McpJson.Deserialize<CampaignProgress>(row.ProgressJson))
            : null);
        return new McpRequestInfo(
            row.RequestId,
            row.Action,
            row.TargetId,
            GetStatus(row),
            row.Summary,
            row.Reason,
            row.RequestedBy,
            row.TokenName,
            preview?.Changes,
            preview?.Warnings,
            McpTime.Utc(row.CreatedUtc),
            McpTime.Utc(row.ExpiresUtc),
            row.DecidedBy,
            McpTime.Utc(row.DecidedUtc),
            McpTime.Utc(row.FinishedUtc),
            result,
            row.Error,
            row.Status == McpStatus.Running && row.DecidedUtc < Now - LongestRun);
    }
}
