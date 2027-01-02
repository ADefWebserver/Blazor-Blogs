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
            GetState(post));
    }

    protected override async Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext context, CancellationToken ct)
    {
        details.Summary = $"Delete post {arguments.PostId}";
        var old = await content.DeletePostAsync(
            arguments.PostId,
            post =>
            {
                context.CheckState(GetState(post));
                return Task.CompletedTask;
            },
            ct);
        details.Before = new { old.Title, old.Date, old.CategoryIds, old.SummaryHtml, old.ContentHtml };
        return new RequestOutcome(new { deletedPostId = old.PostId });
    }

    private static string GetState(PostDetails post) => RequestPreview.HashOf(post.Version);
}
