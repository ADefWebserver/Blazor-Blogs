using System.ComponentModel;
using BlazorBlogs.Data.Models;
using BlazorBlogs.Mcp;
using Microsoft.EntityFrameworkCore;

namespace BlazorBlogs.Data;

/// <summary>New values of a post. Null means unchanged.</summary>
public sealed record PostPatch(
    string Title,
    string SummaryHtml,
    string ContentHtml,
    IReadOnlyList<TextEdit> ContentEdits,
    DateTime? Date,
    IReadOnlyList<int> CategoryIds);

public sealed record TextEdit(
    [property: Description("The text to replace. It must occur exactly once in the stored HTML.")] string OldText,
    [property: Description("The new text. Empty removes the old text.")] string NewText);

/// <summary>New values of a newsletter. Null means unchanged.</summary>
public sealed record NewsletterPatch(
    string Title,
    string ContentHtml,
    IReadOnlyList<TextEdit> ContentEdits,
    DateTime? Date);

public sealed record NewsletterSummary(int NewsletterId, string Title, DateTime Date);

public sealed record NewsletterDetails(int NewsletterId, string Title, string ContentHtml, DateTime Date, string Version);

/// <summary>New values of a category. Null means unchanged.</summary>
public sealed record CategoryPatch(string Title, string Description);

public sealed record CategoryDetails(int CategoryId, string Title, string Description, int PostCount, string Version);

public sealed record PostSummary(int PostId, string Title, DateTime Date, string Author, IReadOnlyList<int> CategoryIds);

public sealed record PostDetails(
    int PostId,
    string Title,
    string SummaryHtml,
    string ContentHtml,
    DateTime Date,
    string Author,
    IReadOnlyList<int> CategoryIds,
    string Version);

/// <summary>
/// Posts, categories and newsletters for the assistant tools. An update needs the version
/// of the record that the caller has read, so that it never overwrites a newer change.
/// </summary>
public sealed class ContentAdministrationService(
    BlazorBlogsContext context,
    BlogsService blogs,
    HtmlContentGuard guard,
    RecordLocks locks,
    TimeProvider time)
{
    public const int PostPageSize = 20;
    public const int NewsletterPageSize = 20;
    public const int CategoryPageSize = 100;
    private const int MaxTitleLength = 500;
    private const int MaxDescriptionLength = 500;

    // The smallest date that the column type "datetime" can hold
    private static readonly DateTime MinDate = new(1753, 1, 1);

    // Posts

    public async Task<PagedResult<PostSummary>> ListPostsAsync(
        string search,
        int? categoryId,
        int page,
        CancellationToken ct)
    {
        CheckPage(page);
        var rows = context.Blogs.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
            rows = rows.Where(x => x.BlogTitle.Contains(search.Trim()));
        if (categoryId is int category)
            rows = rows.Where(x => x.BlogCategory.Any(y => y.CategoryId == category));

        var items = await rows
            .OrderByDescending(x => x.BlogDate)
            .ThenByDescending(x => x.BlogId)
            .Skip((page - 1) * PostPageSize)
            .Take(PostPageSize)
            .Select(x => new PostSummary(
                x.BlogId,
                x.BlogTitle,
                x.BlogDate,
                x.BlogUserName,
                x.BlogCategory.Select(y => y.CategoryId).ToList()))
            .ToListAsync(ct);
        return new PagedResult<PostSummary>(items, page, PostPageSize, await rows.CountAsync(ct));
    }

    public async Task<PostDetails> GetPostAsync(int postId, CancellationToken ct)
    {
        var post = await context.Blogs.AsNoTracking()
            .Where(x => x.BlogId == postId)
            .Select(x => new
            {
                x.BlogTitle,
                x.BlogSummary,
                x.BlogContent,
                x.BlogDate,
                x.BlogUserName,
                CategoryIds = x.BlogCategory.Select(y => y.CategoryId).ToList()
            })
            .SingleOrDefaultAsync(ct)
            ?? throw new KeyNotFoundException($"There is no post {postId}.");

        var categoryIds = post.CategoryIds.Distinct().Order().ToList();
        return new PostDetails(
            postId,
            post.BlogTitle,
            post.BlogSummary,
            post.BlogContent,
            post.BlogDate,
            post.BlogUserName,
            categoryIds,
            GetVersion(post.BlogDate, post.BlogTitle, post.BlogSummary, post.BlogContent, categoryIds));
    }

    public async Task<PostDetails> CreatePostAsync(PostPatch post, string authorUserName, CancellationToken ct)
    {
        var title = CheckTitle(post.Title);
        var content = post.ContentHtml ?? throw Invalid("contentHtml is missing.", "contentHtml");
        var summary = post.SummaryHtml ?? "";
        CheckHtml("contentHtml", content, null);
        CheckHtml("summaryHtml", summary, null);
        var categoryIds = await CheckCategoriesAsync(post.CategoryIds ?? [], ct);

        var created = await blogs.CreateBlogAsync(
            new BlogDTO
            {
                BlogTitle = title,
                BlogSummary = summary,
                BlogContent = content,
                BlogDate = CheckDate(post.Date) ?? time.GetLocalNow().DateTime,
                BlogUserName = authorUserName
            },
            categoryIds.Select(x => x.ToString()));
        return await GetPostAsync(created.BlogId, CancellationToken.None);
    }

    /// <param name="beforeSave">Gets the stored post after all checks. If it throws, nothing is changed.</param>
    public Task<PostDetails> UpdatePostAsync(
        int postId,
        string version,
        PostPatch patch,
        Func<PostDetails, Task> beforeSave,
        CancellationToken ct) =>
        RunAsync(
            $"post:{postId}",
            async () =>
            {
                var old = await GetPostAsync(postId, ct);
                CheckVersion(version, old.Version, "post");
                if (patch is { Title: null, SummaryHtml: null, ContentHtml: null, ContentEdits: null, Date: null, CategoryIds: null })
                    throw Invalid("Send at least one field to change.");

                var content = GetNewContent(old.ContentHtml, patch.ContentHtml, patch.ContentEdits);
                var summary = patch.SummaryHtml ?? old.SummaryHtml;
                CheckHtml("contentHtml", content, old.ContentHtml);
                CheckHtml("summaryHtml", summary, old.SummaryHtml);
                var post = new BlogDTO
                {
                    BlogId = postId,
                    BlogTitle = patch.Title is null ? old.Title : CheckTitle(patch.Title),
                    BlogSummary = summary,
                    BlogContent = content,
                    BlogDate = CheckDate(patch.Date) ?? old.Date
                };
                var categoryIds = patch.CategoryIds is null ? null : await CheckCategoriesAsync(patch.CategoryIds, ct);

                await beforeSave(old);

                var found = categoryIds is null || categoryIds.SequenceEqual(old.CategoryIds)
                    ? await blogs.UpdateBlogAsync(post)
                    : await blogs.UpdateBlogAsync(post, categoryIds.Select(x => x.ToString()));
                if (!found)
                    throw new KeyNotFoundException($"There is no post {postId}.");
                return await GetPostAsync(postId, CancellationToken.None);
            },
            ct);

    /// <param name="beforeDelete">Gets the stored post. If it throws, nothing is deleted.</param>
    /// <returns>The post as it was.</returns>
    public Task<PostDetails> DeletePostAsync(int postId, Func<PostDetails, Task> beforeDelete, CancellationToken ct) =>
        RunAsync(
            $"post:{postId}",
            async () =>
            {
                var old = await GetPostAsync(postId, ct);
                await beforeDelete(old);
                await blogs.DeleteBlogAsync(new BlogDTO { BlogId = postId });
                return old;
            },
            ct);

    // Categories

    public async Task<PagedResult<CategoryDetails>> ListCategoriesAsync(int page, CancellationToken ct)
    {
        CheckPage(page);
        var items = await SelectCategories(context.Categorys
                .OrderBy(x => x.Title)
                .ThenBy(x => x.CategoryId)
                .Skip((page - 1) * CategoryPageSize)
                .Take(CategoryPageSize))
            .ToListAsync(ct);
        return new PagedResult<CategoryDetails>(
            items.Select(AddVersion).ToList(),
            page,
            CategoryPageSize,
            await context.Categorys.CountAsync(ct));
    }

    public async Task<CategoryDetails> GetCategoryAsync(int categoryId, CancellationToken ct) =>
        AddVersion(await SelectCategories(context.Categorys.Where(x => x.CategoryId == categoryId)).SingleOrDefaultAsync(ct)
            ?? throw new KeyNotFoundException($"There is no category {categoryId}."));

    /// <summary>The posts that use a category, in a fixed order.</summary>
    public async Task<IReadOnlyList<int>> GetCategoryPostIdsAsync(int categoryId, CancellationToken ct) =>
        await context.BlogCategory
            .Where(x => x.CategoryId == categoryId)
            .Select(x => x.BlogId)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync(ct);

    public async Task<CategoryDetails> CreateCategoryAsync(CategoryPatch category, CancellationToken ct)
    {
        // BlogsService creates categories too, but does not return the id
        var row = new Categorys
        {
            Title = CheckTitle(category.Title),
            Description = CheckDescription(category.Description) ?? ""
        };
        context.Categorys.Add(row);
        await context.SaveChangesAsync(ct);
        return await GetCategoryAsync(row.CategoryId, CancellationToken.None);
    }

    /// <param name="beforeSave">Gets the stored category after all checks. If it throws, nothing is changed.</param>
    public Task<CategoryDetails> UpdateCategoryAsync(
        int categoryId,
        string version,
        CategoryPatch patch,
        Func<CategoryDetails, Task> beforeSave,
        CancellationToken ct) =>
        RunAsync(
            $"category:{categoryId}",
            async () =>
            {
                var old = await GetCategoryAsync(categoryId, ct);
                CheckVersion(version, old.Version, "category");
                if (patch is { Title: null, Description: null })
                    throw Invalid("Send at least one field to change.");

                var category = new CategoryDTO
                {
                    CategoryId = categoryId.ToString(),
                    Title = patch.Title is null ? old.Title : CheckTitle(patch.Title),
                    Description = CheckDescription(patch.Description) ?? old.Description
                };

                await beforeSave(old);

                if (!await blogs.UpdateCategoryAsync(category))
                    throw new KeyNotFoundException($"There is no category {categoryId}.");
                return await GetCategoryAsync(categoryId, CancellationToken.None);
            },
            ct);

    /// <param name="beforeDelete">Gets the stored category. If it throws, nothing is deleted.</param>
    /// <returns>The category as it was.</returns>
    public Task<CategoryDetails> DeleteCategoryAsync(
        int categoryId,
        Func<CategoryDetails, Task> beforeDelete,
        CancellationToken ct) =>
        RunAsync(
            $"category:{categoryId}",
            async () =>
            {
                var old = await GetCategoryAsync(categoryId, ct);
                await beforeDelete(old);
                await blogs.DeleteCategoryAsync(new CategoryDTO { CategoryId = categoryId.ToString() });
                return old;
            },
            ct);

    // Newsletters

    public async Task<PagedResult<NewsletterSummary>> ListNewslettersAsync(int page, CancellationToken ct)
    {
        CheckPage(page);
        var items = await context.Newsletters.AsNoTracking()
            .OrderByDescending(x => x.NewsletterDate)
            .ThenByDescending(x => x.Id)
            .Skip((page - 1) * NewsletterPageSize)
            .Take(NewsletterPageSize)
            .Select(x => new NewsletterSummary(x.Id, x.NewsletterTitle, x.NewsletterDate))
            .ToListAsync(ct);
        return new PagedResult<NewsletterSummary>(items, page, NewsletterPageSize, await context.Newsletters.CountAsync(ct));
    }

    public async Task<NewsletterDetails> GetNewsletterAsync(int newsletterId, CancellationToken ct)
    {
        var row = await context.Newsletters.AsNoTracking().SingleOrDefaultAsync(x => x.Id == newsletterId, ct)
            ?? throw new KeyNotFoundException($"There is no newsletter {newsletterId}.");
        return new NewsletterDetails(
            row.Id,
            row.NewsletterTitle,
            row.NewsletterContent,
            row.NewsletterDate,
            GetVersion(row.NewsletterDate, row.NewsletterTitle, row.NewsletterContent));
    }

    public async Task<NewsletterDetails> CreateNewsletterAsync(NewsletterPatch newsletter, CancellationToken ct)
    {
        var title = CheckTitle(newsletter.Title);
        var content = newsletter.ContentHtml ?? throw Invalid("contentHtml is missing.", "contentHtml");
        CheckHtml("contentHtml", content, null);

        var created = await blogs.CreateNewslettersAsync(new BlogDTO
        {
            BlogTitle = title,
            BlogContent = content,
            BlogDate = CheckDate(newsletter.Date) ?? time.GetLocalNow().DateTime
        });
        return await GetNewsletterAsync(created.Id, CancellationToken.None);
    }

    /// <param name="beforeSave">Gets the stored newsletter after all checks. If it throws, nothing is changed.</param>
    public Task<NewsletterDetails> UpdateNewsletterAsync(
        int newsletterId,
        string version,
        NewsletterPatch patch,
        Func<NewsletterDetails, Task> beforeSave,
        CancellationToken ct) =>
        RunAsync(
            $"newsletter:{newsletterId}",
            async () =>
            {
                var old = await GetNewsletterAsync(newsletterId, ct);
                CheckVersion(version, old.Version, "newsletter");
                if (patch is { Title: null, ContentHtml: null, ContentEdits: null, Date: null })
                    throw Invalid("Send at least one field to change.");

                var content = GetNewContent(old.ContentHtml, patch.ContentHtml, patch.ContentEdits);
                CheckHtml("contentHtml", content, old.ContentHtml);
                var newsletter = new BlogDTO
                {
                    BlogId = newsletterId,
                    BlogTitle = patch.Title is null ? old.Title : CheckTitle(patch.Title),
                    BlogContent = content,
                    BlogDate = CheckDate(patch.Date) ?? old.Date
                };

                await beforeSave(old);

                if (!await blogs.UpdateNewslettersAsync(newsletter))
                    throw new KeyNotFoundException($"There is no newsletter {newsletterId}.");
                return await GetNewsletterAsync(newsletterId, CancellationToken.None);
            },
            ct);

    /// <summary>Also deletes its campaigns and their send records.</summary>
    /// <param name="beforeDelete">Gets the stored newsletter. If it throws, nothing is deleted.</param>
    /// <returns>The newsletter as it was.</returns>
    public Task<NewsletterDetails> DeleteNewsletterAsync(
        int newsletterId,
        Func<NewsletterDetails, Task> beforeDelete,
        CancellationToken ct) =>
        RunAsync(
            $"newsletter:{newsletterId}",
            async () =>
            {
                var old = await GetNewsletterAsync(newsletterId, ct);
                await beforeDelete(old);
                await blogs.DeleteNewslettersAsync(new BlogDTO { BlogId = newsletterId });
                return old;
            },
            ct);

    private static IQueryable<CategoryDetails> SelectCategories(IQueryable<Categorys> rows) =>
        rows.AsNoTracking().Select(x => new CategoryDetails(
            x.CategoryId,
            x.Title,
            x.Description,
            x.BlogCategory.Select(y => y.BlogId).Distinct().Count(),
            null));

    private static CategoryDetails AddVersion(CategoryDetails category) =>
        category with { Version = GetVersion(category.Title, category.Description) };

    // The lock lets calls of the tools wait for each other. The database step does the same
    // for the pages of the website, which do not know the lock.
    private Task<T> RunAsync<T>(string key, Func<Task<T>> action, CancellationToken ct) =>
        locks.RunAsync(key, () => context.RunInOneStepAsync(action, ct), ct);

    // Checks

    /// <summary>The version of a record that was read back from the database.</summary>
    internal static string GetVersion(params object[] values) => McpJson.Hash(McpJson.Serialize(values))[..16];

    internal static void CheckVersion(string version, string current, string record)
    {
        if (string.IsNullOrWhiteSpace(version))
            throw Invalid("version is missing. Read the record first, and send the version you got.", "version");
        if (!string.Equals(version.Trim(), current, StringComparison.OrdinalIgnoreCase))
            throw new McpToolException(
                McpErrors.Stale,
                $"The {record} was changed after you read it. Read it again and repeat your change.",
                new { currentVersion = current });
    }

    internal static void CheckPage(int page)
    {
        // The upper limit keeps the number of skipped rows inside an int
        if (page is < 1 or > 1_000_000)
            throw Invalid("page starts at 1.", "page");
    }

    internal static McpToolException Invalid(string message, string field = null) =>
        new(McpErrors.ValidationFailed, message, field is null ? null : new { fields = new[] { field } });

    private static string GetNewContent(string old, string content, IReadOnlyList<TextEdit> edits)
    {
        if (edits is null)
            return content ?? old;
        if (content is not null)
            throw Invalid("Send contentHtml or contentEdits, not both.", "contentEdits");
        if (edits.Count == 0)
            throw Invalid("contentEdits is empty.", "contentEdits");

        var text = old;
        for (var i = 0; i < edits.Count; i++)
        {
            var (oldText, newText) = edits[i] ?? throw Invalid($"Edit {i + 1} is empty.", "contentEdits");
            if (string.IsNullOrEmpty(oldText))
                throw Invalid($"oldText of edit {i + 1} is empty.", "contentEdits");

            var first = text.IndexOf(oldText, StringComparison.Ordinal);
            if (first < 0)
                throw Invalid($"oldText of edit {i + 1} was not found. Copy it exactly from the stored HTML.", "contentEdits");
            if (text.IndexOf(oldText, first + 1, StringComparison.Ordinal) >= 0)
                throw Invalid($"oldText of edit {i + 1} was found more than once. Send a longer piece that occurs only once.", "contentEdits");
            text = string.Concat(text.AsSpan(0, first), newText, text.AsSpan(first + oldText.Length));
        }

        return text;
    }

    private void CheckHtml(string field, string html, string stored)
    {
        var problems = guard.FindNewProblems(html, stored);
        if (problems.Count > 0)
            throw new McpToolException(
                McpErrors.ValidationFailed,
                $"{field} has HTML that a tool may not add, such as scripts, styles, forms, comments or tags that are not closed. " +
                "Remove it, or ask the user to add it on the website.",
                new { fields = new[] { field }, problems = problems.Take(20) });
    }

    private async Task<List<int>> CheckCategoriesAsync(IReadOnlyList<int> categoryIds, CancellationToken ct)
    {
        var ids = categoryIds.Distinct().Order().ToList();
        var known = await context.Categorys.Where(x => ids.Contains(x.CategoryId)).Select(x => x.CategoryId).ToListAsync(ct);
        var unknown = ids.Except(known).ToList();
        if (unknown.Count > 0)
            throw new McpToolException(
                McpErrors.ValidationFailed,
                $"Unknown category: {string.Join(", ", unknown)}.",
                new { fields = new[] { "categoryIds" }, unknown });
        return ids;
    }

    private static string CheckTitle(string title)
    {
        title = title?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > MaxTitleLength || title.Any(char.IsControl))
            throw Invalid($"title must have 1 to {MaxTitleLength} characters, without line breaks.", "title");
        return title;
    }

    private static string CheckDescription(string description)
    {
        description = description?.Trim();
        if (description?.Length > MaxDescriptionLength)
            throw Invalid($"description may have at most {MaxDescriptionLength} characters.", "description");
        return description;
    }

    private static DateTime? CheckDate(DateTime? date)
    {
        if (date < MinDate)
            throw Invalid($"date must be {MinDate:yyyy-MM-dd} or later.", "date");
        return date;
    }
}
