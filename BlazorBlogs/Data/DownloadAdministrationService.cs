using BlazorBlogs.Classes;
using BlazorBlogs.Data.Models;
using BlazorBlogs.Mcp;
using Microsoft.EntityFrameworkCore;

namespace BlazorBlogs.Data;

/// <summary>New values of a download. Null means unchanged.</summary>
public sealed record DownloadPatch(string Title, decimal? Price, string Description);

/// <param name="PaidPurchases">Paid and refunded purchases. A download that has any cannot be deleted.</param>
public sealed record DownloadDetails(
    int FileId,
    string Title,
    decimal Price,
    string Description,
    int DownloadCount,
    int PaidPurchases,
    string Version);

/// <summary>The downloads of the site, for the website and the assistant tools.</summary>
public sealed class DownloadAdministrationService(
    BlazorBlogsContext context,
    BlogsService blogs,
    PaidDownloadService paid,
    DownloadStorageService storage,
    RecordLocks locks,
    ILogger<DownloadAdministrationService> logger)
{
    public const int PageSize = 20;
    private const int MaxTitleLength = 500;
    private const int MaxDescriptionLength = 4000;
    private const decimal MaxPrice = 99999999.99m;

    public async Task<PagedResult<DownloadDetails>> ListAsync(int page, CancellationToken ct)
    {
        ContentAdministrationService.CheckPage(page);
        var items = await Select(context.Files
                .OrderByDescending(x => x.Price > 0)
                .ThenBy(x => x.FileName)
                .ThenBy(x => x.FileId)
                .Skip((page - 1) * PageSize)
                .Take(PageSize))
            .ToListAsync(ct);
        return new PagedResult<DownloadDetails>(
            items.Select(AddVersion).ToList(), page, PageSize, await context.Files.CountAsync(ct));
    }

    public async Task<DownloadDetails> GetAsync(int fileId, CancellationToken ct) =>
        AddVersion(await Select(context.Files.Where(x => x.FileId == fileId)).SingleOrDefaultAsync(ct) ?? throw NotFound(fileId));

    /// <summary>Stores a ZIP file and its details.</summary>
    /// <param name="title">Empty: the name of the file.</param>
    /// <returns>The id of the download.</returns>
    public async Task<int> CreateAsync(IFormFile file, string title, decimal price, string description, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            throw Invalid("Select a ZIP file to upload.", "file");
        if (!string.Equals(Path.GetExtension(file.FileName), ".zip", StringComparison.OrdinalIgnoreCase))
            throw Invalid("Only .zip files are accepted.", "file");
        price = CheckPrice(price);
        description = CheckDescription(description);
        title = CheckTitle(string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(file.FileName) : title);

        await using (var source = file.OpenReadStream())
        {
            var signature = new byte[2];
            if (await source.ReadAtLeastAsync(signature, 2, throwOnEndOfStream: false, ct) != 2
                || signature[0] != (byte)'P' || signature[1] != (byte)'K')
                throw Invalid("The uploaded file is not a valid ZIP archive.", "file");
        }

        var saved = await storage.SaveAsync(file);
        try
        {
            var row = new Files
            {
                FileName = title,
                FilePath = saved.StoredName,
                OriginalFileName = saved.OriginalName,
                Price = price,
                Description = description,
                CreateDate = DateTime.Now,
                DownloadCount = 0
            };
            context.Files.Add(row);
            await context.SaveChangesAsync(ct);
            return row.FileId;
        }
        catch
        {
            context.ChangeTracker.Clear();
            storage.Delete(saved.StoredName);
            throw;
        }
    }

    /// <param name="beforeSave">Gets the stored download after all checks. If it throws, nothing is changed.</param>
    public Task<DownloadDetails> UpdateAsync(
        int fileId,
        string version,
        DownloadPatch patch,
        Func<DownloadDetails, Task> beforeSave,
        CancellationToken ct) =>
        RunAsync(
            fileId,
            async () =>
            {
                var old = await GetAsync(fileId, ct);
                ContentAdministrationService.CheckVersion(version, old.Version, "download");
                if (patch is { Title: null, Price: null, Description: null })
                    throw Invalid("Send at least one field to change.");

                var row = await context.Files.AsNoTracking().SingleAsync(x => x.FileId == fileId, ct);
                var file = new FilesDTO
                {
                    FileId = fileId.ToString(),
                    FilePath = row.FilePath,
                    OriginalFileName = row.OriginalFileName,
                    FileName = patch.Title is null ? row.FileName : CheckTitle(patch.Title),
                    Price = patch.Price is decimal price ? CheckPrice(price) : row.Price,
                    Description = patch.Description is null ? row.Description : CheckDescription(patch.Description)
                };
                await beforeSave(old);

                // The Downloads page keeps this context for as long as it is open. Without this,
                // the new values are compared with the ones that the page has saved before, and a
                // value that is the same again is not saved.
                foreach (var entry in context.ChangeTracker.Entries<Files>().Where(x => x.Entity.FileId == fileId).ToList())
                    entry.State = EntityState.Detached;
                if (!await blogs.UpdateFilesAsync(file))
                    throw NotFound(fileId);
                return await GetAsync(fileId, CancellationToken.None);
            },
            ct);

    /// <summary>Deletes the download and its file. Refused if somebody paid for it.</summary>
    /// <param name="beforeDelete">Gets the stored download after all checks. If it throws, nothing is deleted.</param>
    /// <returns>The download as it was.</returns>
    public async Task<DownloadDetails> DeleteAsync(int fileId, Func<DownloadDetails, Task> beforeDelete, CancellationToken ct)
    {
        var (old, path) = await RunAsync(
            fileId,
            async () =>
            {
                var download = await GetAsync(fileId, ct);
                var stored = await GetPathAsync(fileId, ct);
                await CheckCanDeleteAsync(fileId, ct);
                await beforeDelete(download);
                if (!await blogs.DeleteFilesAsync(new FilesDTO { FileId = fileId.ToString() }))
                    throw NotFound(fileId);
                return (download, stored);
            },
            ct);

        try
        {
            storage.Delete(path);
        }
        catch (Exception ex)
        {
            // The download is gone for visitors. Only its file is left.
            logger.LogWarning(ex, "The file {File} of the deleted download {FileId} could not be deleted.", path, fileId);
        }

        return old;
    }

    /// <summary>The name of the stored file.</summary>
    public Task<string> GetPathAsync(int fileId, CancellationToken ct) =>
        context.Files.Where(x => x.FileId == fileId).Select(x => x.FilePath).SingleAsync(ct);

    public async Task CheckCanDeleteAsync(int fileId, CancellationToken ct)
    {
        if (!await paid.CanDeleteFileAsync(fileId, ct))
            throw new McpToolException(McpErrors.Conflict, "This file has purchases and cannot be deleted.");
    }

    /// <summary>The price with two decimals. 0 is free.</summary>
    public static decimal CheckPrice(decimal price) =>
        price is >= 0 and <= MaxPrice
            ? decimal.Round(price, 2)
            : throw Invalid("Enter a valid non-negative price.", "price");

    public static string CheckTitle(string title)
    {
        title = title?.Trim();
        return string.IsNullOrEmpty(title) || title.Length > MaxTitleLength || title.Any(char.IsControl)
            ? throw Invalid($"title must have 1 to {MaxTitleLength} characters, without line breaks.", "title")
            : title;
    }

    public static string CheckDescription(string description)
    {
        description = description?.Trim() ?? "";
        return description.Length > MaxDescriptionLength
            ? throw Invalid($"Description cannot exceed {MaxDescriptionLength} characters.", "description")
            : description;
    }

    private IQueryable<DownloadDetails> Select(IQueryable<Files> files) => files.AsNoTracking()
        .Select(x => new DownloadDetails(
            x.FileId,
            x.FileName,
            x.Price,
            x.Description,
            x.DownloadCount,
            context.FilePurchases.Count(y => y.FileId == x.FileId && (y.Status == "Paid" || y.Status == "Refunded")),
            null));

    private static DownloadDetails AddVersion(DownloadDetails download) => download with
    {
        Version = ContentAdministrationService.GetVersion(download.Title, download.Price, download.Description)
    };

    private Task<T> RunAsync<T>(int fileId, Func<Task<T>> action, CancellationToken ct) =>
        locks.RunAsync($"download:{fileId}", () => context.RunInOneStepAsync(action, ct), ct);

    private static McpToolException Invalid(string message, string field = null) =>
        ContentAdministrationService.Invalid(message, field);

    private static KeyNotFoundException NotFound(int fileId) => new($"There is no download {fileId}.");
}
