using BlazorBlogs.Data;

namespace BlazorBlogs.Mcp.Requests.Actions;

public sealed class DeletePostAction(ContentAdministrationService content, McpAuditDetails details)
    : McpRequestAction<DeletePostAction.Arguments>
{
    public sealed record Arguments(int PostId);

    protected override async Task<RequestPreview> PreviewAsync(Arguments arguments, CancellationToken ct)
    {
        var post = await content.GetPostAsync(arguments.PostId, ct);
        return new RequestPreview(
            $"Delete post {post.PostId} \"{McpText.Cut(post.Title)}\"",
            post.PostId.ToString(),
            [
                new("Title", post.Title, null),
                new("Date", McpText.ShowDate(post.Date), null),
                new("Author", post.Author, null),
                new("Summary (HTML)", post.SummaryHtml, null),
                new("Content (HTML)", post.ContentHtml, null)
            ],
            ["The post is removed from the site at once. This cannot be undone."],
            RequestPreview.HashOf(post.Version));
    }

    protected override async Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext context, CancellationToken ct)
    {
        var old = await content.GetPostAsync(arguments.PostId, ct);
        details.Summary = $"Delete post {old.PostId}";
        details.Before = new { old.Title, old.Date, old.CategoryIds, old.SummaryHtml, old.ContentHtml };
        if (!await content.DeletePostAsync(old.PostId, ct))
            throw new KeyNotFoundException($"There is no post {old.PostId}.");
        return new RequestOutcome(new { deletedPostId = old.PostId });
    }
}
