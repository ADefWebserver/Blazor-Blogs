using BlazorBlogs.Data.Models;
using BlazorBlogs.Mcp;
using Microsoft.EntityFrameworkCore;
using System.Net;

namespace BlazorBlogs.Data;

/// <param name="Path">As it is used in HTML, for example "uploads/trip/beach.png".</param>
public sealed record MediaItem(string Path, bool IsFolder, long Size, DateTime ChangedUtc);

public sealed record MediaFolder(string Path, IReadOnlyList<MediaItem> Items);

public sealed record MediaUsage(
    IReadOnlyList<int> PostIds,
    IReadOnlyList<int> NewsletterIds,
    bool UsedAsLogo,
    bool UsedInHeader)
{
    public bool IsUsed => PostIds.Count > 0 || NewsletterIds.Count > 0 || UsedAsLogo || UsedInHeader;
}

/// <summary>The pictures of the site. Never leaves the folder "uploads" and never follows a link.</summary>
public sealed class MediaLibraryService(UserContentPaths paths, BlazorBlogsContext context)
{
    public const long MaxImageBytes = 10L * 1024 * 1024;
    public const int MaxNameLength = 100;
    private const string Root = "uploads";

    /// <summary>
    /// Held by everything that adds or deletes files here. Without it, a new file could get
    /// into a folder between the check of the folder and its deletion.
    /// </summary>
    internal static readonly SemaphoreSlim ChangeLock = new(1, 1);

    // The first line is what Windows refuses. The second line has a meaning in addresses.
    private const string BadCharacters = "<>:\"/\\|?*" + "#%";

    private static readonly string[] DeviceNames =
        ["CON", "PRN", "AUX", "NUL",
         "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
         "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];

    /// <summary>The content of a folder, folders first.</summary>
    /// <param name="folder">"" or "uploads" for the top, or for example "uploads/trip".</param>
    public MediaFolder List(string folder)
    {
        var full = Resolve(folder);
        if (!Directory.Exists(full))
            return full == RootPath ? new MediaFolder(Root, []) : throw NotFound(folder);

        return new MediaFolder(
            ToPath(full),
            new DirectoryInfo(full).EnumerateFileSystemInfos()
                .Where(x => !IsLink(x))
                .Select(ToItem)
                .OrderByDescending(x => x.IsFolder)
                .ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
                .ToList());
    }

    /// <summary>A file, or all files of a folder and the folders in it.</summary>
    public IReadOnlyList<MediaItem> ListFiles(string path) => ListEntries(path).Where(x => !x.IsFolder).ToList();

    /// <summary>Like <see cref="ListFiles"/>, and also the folders in the folder, which can be empty.</summary>
    public IReadOnlyList<MediaItem> ListEntries(string path)
    {
        var full = Resolve(path);
        if (File.Exists(full))
            return [ToItem(new FileInfo(full))];
        if (!Directory.Exists(full))
            throw NotFound(path);

        return new DirectoryInfo(full)
            .EnumerateFileSystemInfos("*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            })
            .Select(ToItem)
            .OrderBy(x => x.Path, StringComparer.Ordinal)
            .ToList();
    }

    public bool IsFolder(string path) => Directory.Exists(Resolve(path));

    /// <returns>The path of the new folder.</returns>
    public string CreateFolder(string parent, string name)
    {
        name = name?.Trim() ?? "";
        if (FindNameProblem(name) is string problem)
            throw Invalid($"The folder name {problem}.", "name");

        var folder = Resolve(parent);
        var full = Path.Combine(folder, name);

        ChangeLock.Wait();
        try
        {
            // The parent may just have been deleted. Creating it again would be a surprise.
            if (folder != RootPath && !Directory.Exists(folder))
                throw NotFound(parent);
            if (Directory.Exists(full) || File.Exists(full))
                throw new McpToolException(McpErrors.Conflict, $"{ToPath(full)} already exists.");

            Directory.CreateDirectory(full);
            return ToPath(full);
        }
        finally
        {
            ChangeLock.Release();
        }
    }

    /// <summary>Stores a PNG, JPEG, GIF or WebP image. An existing file is never replaced.</summary>
    /// <returns>The path for use in HTML.</returns>
    public async Task<string> SaveImageAsync(Stream content, string fileName, string folder, CancellationToken ct)
    {
        var directory = Resolve(folder);
        if (directory != RootPath && !Directory.Exists(directory))
            throw NotFound(folder);

        await ChangeLock.WaitAsync(ct);
        try
        {
            return await SaveImageAsync(content, fileName, folder, directory, ct);
        }
        finally
        {
            ChangeLock.Release();
        }
    }

    private async Task<string> SaveImageAsync(
        Stream content,
        string fileName,
        string folder,
        string directory,
        CancellationToken ct)
    {
        // Deleted while this call waited
        if (directory != RootPath && !Directory.Exists(directory))
            throw NotFound(folder);

        fileName = Path.GetFileName((fileName ?? "").Replace('\\', '/'));
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        var start = new byte[12];
        var length = await content.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, ct);
        var found = FindImageType(start.AsSpan(0, length));
        if (found is null || found != (extension == ".jpeg" ? ".jpg" : extension))
            throw Invalid("The file must be a PNG, JPEG, GIF or WebP image, and its name must end with the matching extension.", "file");

        var name = CleanName(Path.GetFileNameWithoutExtension(fileName));
        Directory.CreateDirectory(directory);
        for (var number = 1; number <= 1000; number++)
        {
            var full = Path.Combine(directory, number == 1 ? name + extension : $"{name}-{number}{extension}");
            FileStream file;
            try
            {
                file = new FileStream(full, FileMode.CreateNew, FileAccess.Write);
            }
            catch (IOException) when (File.Exists(full) || Directory.Exists(full))
            {
                continue;
            }

            try
            {
                await using (file)
                {
                    await file.WriteAsync(start.AsMemory(0, length), ct);
                    await CopyAsync(content, file, MaxImageBytes - length, ct);
                }
            }
            catch
            {
                File.Delete(full);
                throw;
            }

            return ToPath(full);
        }

        throw new McpToolException(McpErrors.Conflict, "Too many files have this name. Choose another name.");
    }

    /// <summary>Where a file, or any file of a folder, is used.</summary>
    public async Task<MediaUsage> FindUsageAsync(string path, CancellationToken ct)
    {
        var full = Resolve(path);
        var text = ToPath(full);
        if (Directory.Exists(full))
            text += "/";

        // The same path as a browser, the HTML editor or an assistant may write it
        var variants = new[]
        {
            text,
            string.Join('/', text.Split('/').Select(Uri.EscapeDataString)),
            text.Replace(" ", "%20"),
            WebUtility.HtmlEncode(text)
        }.Distinct();

        var posts = new SortedSet<int>();
        var newsletters = new SortedSet<int>();
        var logo = false;
        var header = false;
        foreach (var variant in variants)
        {
            posts.UnionWith(await context.Blogs
                .Where(x => x.BlogContent.Contains(variant) || x.BlogSummary.Contains(variant))
                .Select(x => x.BlogId)
                .ToListAsync(ct));
            newsletters.UnionWith(await context.Newsletters
                .Where(x => x.NewsletterContent.Contains(variant))
                .Select(x => x.Id)
                .ToListAsync(ct));
            var settings = await context.Settings
                .Where(x => (x.SettingName == "ApplicationLogo" || x.SettingName == "ApplicationHeader")
                    && x.SettingValue.Contains(variant))
                .Select(x => x.SettingName)
                .ToListAsync(ct);
            logo |= settings.Contains("ApplicationLogo");
            header |= settings.Contains("ApplicationHeader");
        }

        return new MediaUsage([.. posts], [.. newsletters], logo, header);
    }

    /// <summary>Deletes a file, or a folder with everything in it.</summary>
    /// <param name="beforeDelete">Gets what <see cref="ListEntries"/> returns. If it throws, nothing is deleted.</param>
    public void Delete(string path, Action<IReadOnlyList<MediaItem>> beforeDelete = null)
    {
        var full = Resolve(path);
        if (full == RootPath)
            throw Invalid("The folder uploads itself cannot be deleted.", "path");

        ChangeLock.Wait();
        try
        {
            beforeDelete?.Invoke(ListEntries(path));
            if (File.Exists(full))
                File.Delete(full);
            else if (Directory.Exists(full))
                Directory.Delete(full, true);
            else
                throw NotFound(path);
        }
        finally
        {
            ChangeLock.Release();
        }
    }

    private string RootPath => Path.GetFullPath(paths.UploadsPath).TrimEnd(Path.DirectorySeparatorChar);

    private string Resolve(string path)
    {
        var parts = string.IsNullOrEmpty(path) ? [Root] : path.Replace('\\', '/').TrimEnd('/').Split('/');
        if (parts[0] != Root
            || parts.Any(x => x.Length == 0 || x.EndsWith('.') || x.EndsWith(' ') || x.Contains(':') || x.Any(char.IsControl)))
            throw Invalid("The path must start with uploads, for example uploads/trip, and must not leave this folder.", "path");

        var root = RootPath;
        var full = Path.GetFullPath(Path.Combine([root, .. parts[1..]]));
        if (full != root && !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw Invalid("The path must not leave the folder uploads.", "path");

        // A link inside "uploads" can lead to any place of the server
        for (var current = full; current.Length > root.Length; current = Path.GetDirectoryName(current)!)
        {
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.Exists && IsLink(info))
                throw Invalid("The path leads through a link, which is not allowed.", "path");
        }

        return full;
    }

    private string ToPath(string full)
    {
        var relative = Path.GetRelativePath(RootPath, full).Replace('\\', '/');
        return relative == "." ? Root : $"{Root}/{relative}";
    }

    private MediaItem ToItem(FileSystemInfo info) =>
        new(ToPath(info.FullName), info is DirectoryInfo, info is FileInfo file ? file.Length : 0, info.LastWriteTimeUtc);

    private static bool IsLink(FileSystemInfo info) => info.Attributes.HasFlag(FileAttributes.ReparsePoint);

    private static string FindNameProblem(string name)
    {
        if (name.Length is 0 or > MaxNameLength)
            return $"must have 1 to {MaxNameLength} characters";
        if (name.Any(x => char.IsControl(x) || BadCharacters.Contains(x)))
            return $"must not contain any of these characters: {BadCharacters}";
        if (name.StartsWith('.') || name.EndsWith('.'))
            return "must not start or end with a dot";
        return DeviceNames.Contains(name.Split('.')[0].Trim(), StringComparer.OrdinalIgnoreCase)
            ? "is reserved by Windows"
            : null;
    }

    private static string CleanName(string name)
    {
        name = new string(name.Select(x => char.IsControl(x) || BadCharacters.Contains(x) ? '-' : x).ToArray())
            .Trim(' ', '.');
        if (name.Length > MaxNameLength)
            name = name[..(char.IsHighSurrogate(name[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength)].TrimEnd(' ', '.');
        return FindNameProblem(name) is null ? name : "image";
    }

    private static string FindImageType(ReadOnlySpan<byte> start) =>
        start.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? ".png"
        : start.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? ".jpg"
        : start.StartsWith("GIF87a"u8) || start.StartsWith("GIF89a"u8) ? ".gif"
        : start.Length >= 12 && start.StartsWith("RIFF"u8) && start[8..].StartsWith("WEBP"u8) ? ".webp"
        : null;

    private static async Task CopyAsync(Stream source, Stream target, long most, CancellationToken ct)
    {
        var buffer = new byte[81920];
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            most -= read;
            if (most < 0)
                throw Invalid($"The image is larger than {MaxImageBytes / 1024 / 1024} MB.", "file");
            await target.WriteAsync(buffer.AsMemory(0, read), ct);
        }
    }

    private static McpToolException Invalid(string message, string field) =>
        ContentAdministrationService.Invalid(message, field);

    private static KeyNotFoundException NotFound(string path) => new($"There is no file or folder {path}.");
}
