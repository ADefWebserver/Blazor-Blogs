using System.ComponentModel;
using BlazorBlogs.Data;
using BlazorBlogs.Mcp.Requests;
using ModelContextProtocol.Server;

namespace BlazorBlogs.Mcp.Tools;

[McpServerToolType]
public sealed class PostTools(
    McpCallerAccessor callers,
    ContentAdministrationService content,
    McpRequestSender requests,
    McpAuditService audit,
    McpAuditDetails details,
    TimeProvider time)
{
    [McpServerTool(Name = "list_posts", Title = "List posts", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read)]
    [Description("Lists posts, the newest first, 20 a page, without their content.")]
    public async Task<object> ListPosts(
        [Description("Only posts with this text in the title.")] string search = null,
        [Description("Only posts in this category.")] int? categoryId = null,
        [Description("The page, from 1.")] int page = 1,
        CancellationToken ct = default)
    {
        var caller = await callers.GetAsync();
        var posts = await content.ListPostsAsync(search, categoryId, page, ct);
        return new
        {
            posts = posts.Items.Select(x => new
            {
                postId = x.PostId,
                title = McpText.Cut(x.Title),
                date = McpText.ShowDate(x.Date),
                author = McpText.HideAddress(McpText.Cut(x.Author)),
                categoryIds = x.CategoryIds,
                url = GetUrl(caller, x.PostId)
            }),
            page = posts.Page,
            pageSize = posts.PageSize,
            total = posts.Total
        };
    }

    [McpServerTool(Name = "get_post", Title = "Get a post", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read)]
    [Description("Returns a post with its HTML and its version. Long content comes in parts of up to 30,000 characters: call again with offset = nextOffset until there is no nextOffset, and check that the version stays the same.")]
    public async Task<object> GetPost(
        [Description("The id of the post.")] int postId,
        [Description("Where the part of the content starts. Use nextOffset of the last answer.")] int offset = 0,
        CancellationToken ct = default)
    {
        var caller = await callers.GetAsync();
        var post = await content.GetPostAsync(postId, ct);
        var part = McpText.GetPart(post.ContentHtml, offset);
        // Only the first answer has the summary, and a very long one is cut
        var summary = offset == 0 ? McpText.GetSummary(post.SummaryHtml) : null;
        return new
        {
            postId,
            title = post.Title,
            date = McpText.ShowDate(post.Date),
            author = McpText.HideAddress(post.Author),
            categoryIds = post.CategoryIds,
            url = GetUrl(caller, postId),
            version = post.Version,
            summaryHtml = summary?.Text,
            summaryIsCut = summary?.NextOffset is null ? (bool?)null : true,
            contentHtml = part.Text,
            offset,
            nextOffset = part.NextOffset,
            totalChars = part.TotalChars
        };
    }

    [McpServerTool(Name = "create_post", Title = "Create a post", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Write)]
    [Description("Creates a post. It is public at once, also with a date in the future: show the text to the user first. Scripts, styles and forms are refused.")]
    public async Task<object> CreatePost(
        [Description("The title, 1 to 500 characters of plain text.")] string title,
        [Description("The content as HTML.")] string contentHtml,
        [Description("A short summary as HTML. Send one: the home page shows only the title and the summary.")] string summaryHtml = null,
        [Description("The date of the post, for example 2027-01-31T09:30:00. Without an offset it is the time of the server. The default is now.")] string date = null,
        [Description("The ids of the categories.")] int[] categoryIds = null,
        CancellationToken ct = default)
    {
        var caller = await callers.GetAsync();
        details.Summary = "Create a post";
        var post = await content.CreatePostAsync(
            new PostPatch(title, summaryHtml, contentHtml, null, McpText.ReadDate(date, time), categoryIds),
            caller.UserName,
            ct);
        details.TargetId = post.PostId.ToString();
        details.Summary = $"Create post {post.PostId}";
        return ToResult(caller, post);
    }

    [McpServerTool(Name = "update_post", Title = "Update a post", ReadOnly = false, Destructive = true)]
    [McpToolInfo(McpToolKind.Write)]
    [Description("Changes a post. The change is public at once: show it to the user first. Send only the fields that change. For a small change send contentEdits instead of the whole content.")]
    public async Task<object> UpdatePost(
        [Description("The id of the post.")] int postId,
        [Description("The version from get_post.")] string version,
        [Description("The new title.")] string title = null,
        [Description("The new summary as HTML.")] string summaryHtml = null,
        [Description("The whole new content as HTML. Not together with contentEdits.")] string contentHtml = null,
        [Description("Pieces of the stored HTML to replace, in this order.")] TextEdit[] contentEdits = null,
        [Description("The new date, for example 2027-01-31T09:30:00. Without an offset it is the time of the server.")] string date = null,
        [Description("All categories of the post. They replace the old ones.")] int[] categoryIds = null,
        CancellationToken ct = default)
    {
        var caller = await callers.GetAsync();
        details.TargetId = postId.ToString();
        details.Summary = $"Update post {postId}";
        var post = await content.UpdatePostAsync(
            postId,
            version,
            new PostPatch(title, summaryHtml, contentHtml, contentEdits, McpText.ReadDate(date, time), categoryIds),
            async old =>
            {
                details.Before = new { old.Title, old.Date, old.CategoryIds, old.SummaryHtml, old.ContentHtml };
                await audit.SaveBeforeAsync(McpAuditSubject.From(caller), "update_post", details, ct);
            },
            ct);
        return ToResult(caller, post);
    }

    [McpServerTool(Name = "request_delete_post", Title = "Ask to delete a post", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator to delete a post. Changes nothing until the request is approved on the website.")]
    public Task<object> RequestDeletePost(
        [Description("The id of the post.")] int postId,
        [Description("Why, in 1 to 500 characters. The administrator sees it.")] string reason,
        CancellationToken ct = default) =>
        requests.AskAsync("delete_post", new { postId }, reason, ct);

    private object ToResult(McpCaller caller, PostDetails post) => new
    {
        postId = post.PostId,
        title = post.Title,
        date = McpText.ShowDate(post.Date),
        url = GetUrl(caller, post.PostId),
        version = post.Version,
        @public = true,
        note = post.Date > time.GetLocalNow().DateTime
            ? "The date is in the future, but the post is already public."
            : null
    };

    private static string GetUrl(McpCaller caller, int postId) =>
        $"{caller.BaseUrl.TrimEnd('/')}/ViewBlogPost/{postId}";
}
