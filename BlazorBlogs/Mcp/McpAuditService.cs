using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BlazorBlogs.Mcp;

/// <summary>
/// Writes the assistant activity. It always uses its own scope, so that a failed save of a
/// tool cannot disturb it.
/// </summary>
public sealed class McpAuditService(
    IServiceScopeFactory scopes,
    TimeProvider time,
    IOptionsMonitor<McpOptions> options,
    ILogger<McpAuditService> logger)
{
    public const string Started = "Started";
    public const string Ok = "Ok";
    public const int PageSize = 20;

    private static readonly TimeSpan CleanupInterval = TimeSpan.FromHours(1);
    private long _nextCleanupTicks;

    /// <summary>
    /// Saves the old content before it is overwritten. If this throws, the change must not
    /// happen: the old content would be lost.
    /// </summary>
    public async Task SaveBeforeAsync(
        McpAuditSubject who,
        string tool,
        McpAuditDetails details,
        CancellationToken ct)
    {
        // The database step runs again after an error that may pass. Its check of the version
        // makes sure that the old content is still the same.
        if (details.StartedAuditId is not null)
            return;

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<BlazorBlogsContext>();
            var row = CreateRow(who, tool, details, Started, 0);
            context.McpAuditLog.Add(row);
            await context.SaveChangesAsync(ct);
            details.StartedAuditId = row.AuditId;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The old content could not be saved before {Tool} on {TargetId}.", tool, details.TargetId);
            throw new McpToolException(
                McpErrors.Unavailable,
                "The old content could not be saved, so nothing was changed. Try again later.");
        }
    }

    /// <summary>
    /// Writes the outcome. It never throws: the change has already happened, and an error
    /// would make the assistant repeat it. The row then stays at "Started".
    /// </summary>
    /// <param name="isChange">True also writes one line to the log of the website.</param>
    public async Task FinishAsync(
        McpAuditSubject who,
        string tool,
        McpAuditDetails details,
        string outcome,
        bool isChange,
        int durationMs)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<BlazorBlogsContext>();

            var row = CreateRow(who, tool, details, outcome, durationMs);
            var started = details.StartedAuditId is long id
                ? await context.McpAuditLog.FindAsync(id)
                : null;
            if (started is null)
            {
                context.McpAuditLog.Add(row);
            }
            else
            {
                started.TargetId = row.TargetId;
                started.Summary = row.Summary;
                started.Outcome = row.Outcome;
                started.DurationMs = row.DurationMs;
            }

            await context.SaveChangesAsync();

            if (isChange && outcome == Ok)
            {
                await scope.ServiceProvider.GetRequiredService<BlogsService>().CreateLogAsync(new Logs
                {
                    LogDate = time.GetLocalNow().DateTime,
                    LogAction = Cut($"Assistant \"{who.TokenName}\", {tool}: {row.Summary}", 4000),
                    LogUserName = who.UserName,
                    LogIpaddress = who.IpAddress ?? ""
                });
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The outcome {Outcome} of {Tool} on {TargetId} could not be recorded.", outcome, tool, details.TargetId);
        }

        await CleanUpAsync();
    }

    /// <summary>
    /// The newest entries first. BeforeJson is empty instead of the old content, which can
    /// be long: <see cref="GetBeforeAsync"/> reads it.
    /// </summary>
    public async Task<PagedResult<McpAuditEntry>> ListAsync(int page, CancellationToken ct)
    {
        page = Math.Max(1, page);
        await using var scope = scopes.CreateAsyncScope();
        var rows = scope.ServiceProvider.GetRequiredService<BlazorBlogsContext>().McpAuditLog.AsNoTracking();

        var items = await rows
            .OrderByDescending(x => x.AuditId)
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .Select(x => new McpAuditEntry
            {
                AuditId = x.AuditId,
                CreatedUtc = x.CreatedUtc,
                TokenId = x.TokenId,
                TokenName = x.TokenName,
                UserName = x.UserName,
                Tool = x.Tool,
                TargetId = x.TargetId,
                ReferenceId = x.ReferenceId,
                Outcome = x.Outcome,
                Summary = x.Summary,
                BeforeJson = x.BeforeJson == null ? null : "",
                DurationMs = x.DurationMs,
                IpAddress = x.IpAddress
            })
            .ToListAsync(ct);
        foreach (var item in items)
            item.CreatedUtc = McpTime.Utc(item.CreatedUtc);
        return new PagedResult<McpAuditEntry>(items, page, PageSize, await rows.CountAsync(ct));
    }

    public async Task<string> GetBeforeAsync(long auditId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<BlazorBlogsContext>().McpAuditLog.AsNoTracking()
            .Where(x => x.AuditId == auditId)
            .Select(x => x.BeforeJson)
            .SingleOrDefaultAsync(ct);
    }

    private McpAuditEntry CreateRow(
        McpAuditSubject who,
        string tool,
        McpAuditDetails details,
        string outcome,
        int durationMs) => new()
        {
            CreatedUtc = time.GetUtcNow().UtcDateTime,
            TokenId = who.TokenId,
            TokenName = Cut(who.TokenName, 100),
            UserName = Cut(who.UserName ?? "", 256),
            Tool = Cut(tool, 60),
            TargetId = Cut(details.TargetId, 450),
            ReferenceId = who.ReferenceId,
            Outcome = Cut(outcome, 30),
            Summary = Cut(details.Summary ?? tool, 1000),
            BeforeJson = details.Before is null ? null : McpJson.Serialize(details.Before),
            DurationMs = durationMs,
            IpAddress = Cut(who.IpAddress, 64)
        };

    // Removes old rows, at most once an hour
    private async Task CleanUpAsync()
    {
        var now = time.GetUtcNow();
        var next = Interlocked.Read(ref _nextCleanupTicks);
        if (now.UtcTicks < next
            || Interlocked.CompareExchange(ref _nextCleanupTicks, (now + CleanupInterval).UtcTicks, next) != next)
            return;

        try
        {
            const int most = 1000;
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<BlazorBlogsContext>();
            var settings = options.CurrentValue;

            var auditLimit = now.UtcDateTime.AddDays(-settings.AuditDays);
            context.McpAuditLog.RemoveRange(await context.McpAuditLog
                .Where(x => x.CreatedUtc < auditLimit)
                .OrderBy(x => x.AuditId)
                .Select(x => new McpAuditEntry { AuditId = x.AuditId })
                .Take(most)
                .ToListAsync());
            context.McpAccessTokens.RemoveRange(await context.McpAccessTokens
                .Where(x => x.ExpiresUtc < auditLimit || x.RevokedUtc < auditLimit)
                .OrderBy(x => x.TokenId)
                .Take(most)
                .ToListAsync());

            var requestLimit = now.UtcDateTime.AddDays(-settings.RequestDays);
            context.McpRequests.RemoveRange(await context.McpRequests
                .Where(x => (x.FinishedUtc ?? x.ExpiresUtc) < requestLimit)
                .OrderBy(x => x.RequestId)
                .Take(most)
                .ToListAsync());
            context.McpUploads.RemoveRange(await context.McpUploads
                .Where(x => (x.FinishedUtc ?? x.ExpiresUtc) < requestLimit)
                .OrderBy(x => x.UploadId)
                .Take(most)
                .ToListAsync());

            await context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Old assistant activity could not be removed.");
        }
    }

    private static string Cut(string text, int length) =>
        text is null || text.Length <= length ? text : text[..(length - 3)] + "...";
}
