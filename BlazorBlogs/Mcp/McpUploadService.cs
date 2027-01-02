using System.Diagnostics;
using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BlazorBlogs.Mcp;

/// <summary>What the assistant said about the file.</summary>
public sealed record McpUploadDetails(string Folder, string Title, decimal? Price, string Description);

/// <param name="Interrupted">The site stopped while it stored the file.</param>
public sealed record McpUploadInfo(
    Guid UploadId,
    string Kind,
    string Status,
    McpUploadDetails Details,
    string RequestedBy,
    string TokenName,
    DateTime CreatedUtc,
    DateTime ExpiresUtc,
    DateTime? FinishedUtc,
    string ResultJson,
    string Error,
    bool Interrupted);

/// <summary>
/// Upload links: an assistant creates one, and an administrator opens it in the browser and
/// chooses the file. A link stores one file. A wrong file leaves it open for another try.
/// </summary>
public sealed class McpUploadService(
    IServiceScopeFactory scopes,
    McpAuditService audit,
    McpPeople people,
    TimeProvider time,
    IOptionsMonitor<McpOptions> options,
    ILogger<McpUploadService> logger)
{
    public const string Image = "image";
    public const string Download = "download";
    public const string Theme = "theme";
    public const int PageSize = 20;
    private static readonly string[] Kinds = [Image, Download, Theme];
    private static readonly TimeSpan LongestRun = TimeSpan.FromMinutes(10);

    public async Task<McpUploadInfo> CreateAsync(McpCaller caller, string kind, McpUploadDetails details, CancellationToken ct)
    {
        kind = kind?.Trim().ToLowerInvariant();
        if (!Kinds.Contains(kind))
            throw new McpToolException(
                McpErrors.ValidationFailed,
                "kind must be image, download or theme.",
                new { fields = new[] { "kind" }, allowed = Kinds });
        if (kind != Image && details.Folder is not null)
            throw ContentAdministrationService.Invalid("folder is only for an image.", "folder");
        if (kind != Download && (details.Title ?? details.Description) is not null)
            throw ContentAdministrationService.Invalid("title and description are only for a download.", "title");
        if (kind != Download && details.Price is not null)
            throw ContentAdministrationService.Invalid("price is only for a download.", "price");

        await using var scope = scopes.CreateAsyncScope();
        details = kind switch
        {
            // Says at once if the folder does not exist
            Image => details with { Folder = scope.ServiceProvider.GetRequiredService<MediaLibraryService>().List(details.Folder).Path },
            Download => details with
            {
                Title = string.IsNullOrWhiteSpace(details.Title) ? null : DownloadAdministrationService.CheckTitle(details.Title),
                Price = DownloadAdministrationService.CheckPrice(details.Price ?? 0),
                Description = DownloadAdministrationService.CheckDescription(details.Description)
            },
            _ => details
        };

        var row = new McpUpload
        {
            UploadId = Guid.NewGuid(),
            TokenId = caller.TokenId,
            TokenName = caller.TokenName,
            RequestedByUserId = caller.UserId,
            RequestedBy = caller.UserName,
            Kind = kind,
            DetailsJson = McpJson.Serialize(details),
            Status = McpStatus.Waiting,
            CreatedUtc = Now,
            ExpiresUtc = Now.AddMinutes(options.CurrentValue.UploadLinkMinutes)
        };
        var context = GetContext(scope);
        context.McpUploads.Add(row);
        await context.SaveChangesAsync(ct);
        return ToInfo(row);
    }

    /// <param name="onlyUserId">Null on the website: every administrator sees all uploads.</param>
    /// <returns>Null if there is no such upload, or if another user asked for it.</returns>
    public async Task<McpUploadInfo> GetAsync(Guid uploadId, string onlyUserId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var row = await GetContext(scope).McpUploads.AsNoTracking().SingleOrDefaultAsync(x => x.UploadId == uploadId, ct);
        return row is null || (onlyUserId is not null && row.RequestedByUserId != onlyUserId) ? null : ToInfo(row);
    }

    public async Task<PagedResult<McpUploadInfo>> ListAsync(int page, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var rows = GetContext(scope).McpUploads.AsNoTracking();
        var items = await rows
            .OrderByDescending(x => x.CreatedUtc)
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .ToListAsync(ct);
        return new PagedResult<McpUploadInfo>(items.Select(ToInfo).ToList(), page, PageSize, await rows.CountAsync(ct));
    }

    /// <summary>Stores the file that an administrator chose. The result or the error is in the upload.</summary>
    /// <exception cref="McpToolException">"forbidden" if the person is no longer an administrator.</exception>
    /// <exception cref="KeyNotFoundException">There is no such upload.</exception>
    public async Task<McpUploadInfo> StoreAsync(Guid uploadId, string userId, IFormFile file, CancellationToken ct)
    {
        var uploader = await people.GetApproverAsync(userId, ct);
        await using var scope = scopes.CreateAsyncScope();
        var context = GetContext(scope);
        var row = await context.McpUploads.SingleOrDefaultAsync(x => x.UploadId == uploadId, ct)
            ?? throw new KeyNotFoundException("There is no such upload.");
        if (GetStatus(row) != McpStatus.Waiting)
            return ToInfo(row);

        if (await people.FindAskerProblemAsync(row.TokenId, row.RequestedByUserId, ct) is string problem)
        {
            row.Status = McpStatus.Cancelled;
            row.FinishedUtc = Now;
            row.Error = problem;
            await TrySaveAsync(context, ct);
            return await GetAsync(uploadId, null, ct);
        }

        // Saved first: a second click then finds "Running" and stores nothing
        row.Status = McpStatus.Running;
        row.StartedUtc = Now;
        row.Error = null;
        if (!await TrySaveAsync(context, ct))
            return await GetAsync(uploadId, null, ct);

        // The whole file has arrived, so closing the browser stops nothing
        var started = Stopwatch.GetTimestamp();
        var details = new McpAuditDetails { Summary = $"Upload of a file ({row.Kind}) by {uploader}" };
        var outcome = McpAuditService.Ok;
        try
        {
            if (file is null || file.Length == 0)
                throw ContentAdministrationService.Invalid("Choose a file.", "file");

            await using var storeScope = scopes.CreateAsyncScope();
            var (targetId, result) = await StoreFileAsync(
                storeScope.ServiceProvider,
                row.Kind,
                McpJson.Deserialize<McpUploadDetails>(row.DetailsJson),
                file);
            details.TargetId = McpText.Cut(targetId, 190);
            row.ResultJson = McpJson.Serialize(result);
            row.Status = McpStatus.Done;
            row.FinishedUtc = Now;
        }
        catch (Exception ex)
        {
            var error = McpErrorMapper.Map(ex, $"upload_{row.Kind}", logger);
            outcome = error.Code;
            row.Status = McpStatus.Waiting;
            row.Error = McpText.Cut(error.Message, 990);
        }

        await context.SaveChangesAsync(CancellationToken.None);
        await audit.FinishAsync(
            new McpAuditSubject(row.TokenId, row.TokenName, row.RequestedBy, null, row.UploadId),
            $"upload_{row.Kind}",
            details,
            outcome,
            isChange: true,
            (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return ToInfo(row);
    }

    public static string GetUrl(McpCaller caller, Guid uploadId) =>
        $"{caller.BaseUrl.TrimEnd('/')}/assistants/uploads/{uploadId}";

    private static async Task<(string TargetId, object Result)> StoreFileAsync(
        IServiceProvider services,
        string kind,
        McpUploadDetails details,
        IFormFile file)
    {
        switch (kind)
        {
            case Image:
            {
                if (file.Length > MediaLibraryService.MaxImageBytes)
                    throw ContentAdministrationService.Invalid(
                        $"The image is larger than {MediaLibraryService.MaxImageBytes / 1024 / 1024} MB.", "file");
                await using var content = file.OpenReadStream();
                var path = await services.GetRequiredService<MediaLibraryService>()
                    .SaveImageAsync(content, file.FileName, details.Folder, CancellationToken.None);
                return (path, new { path });
            }
            case Download:
            {
                var id = await services.GetRequiredService<DownloadAdministrationService>()
                    .CreateAsync(file, details.Title, details.Price ?? 0, details.Description, CancellationToken.None);
                return (id.ToString(), new { downloadId = id });
            }
            default:
            {
                await using var content = file.OpenReadStream();
                var theme = await services.GetRequiredService<IThemePackageService>()
                    .ImportAsync(content, file.FileName, CancellationToken.None);
                return (theme.ThemePackageId.ToString(), new { themeId = theme.ThemePackageId, name = theme.Name, active = false });
            }
        }
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private static BlazorBlogsContext GetContext(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<BlazorBlogsContext>();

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

    private string GetStatus(McpUpload row) =>
        row.Status == McpStatus.Waiting && row.ExpiresUtc <= Now ? McpStatus.Expired : row.Status;

    private McpUploadInfo ToInfo(McpUpload row) => new(
        row.UploadId,
        row.Kind,
        GetStatus(row),
        McpJson.Deserialize<McpUploadDetails>(row.DetailsJson),
        row.RequestedBy,
        row.TokenName,
        McpTime.Utc(row.CreatedUtc),
        McpTime.Utc(row.ExpiresUtc),
        McpTime.Utc(row.FinishedUtc),
        row.ResultJson,
        row.Error,
        row.Status == McpStatus.Running && row.StartedUtc < Now - LongestRun);
}
