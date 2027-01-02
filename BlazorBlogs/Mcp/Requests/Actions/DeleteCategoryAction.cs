using BlazorBlogs.Data;

namespace BlazorBlogs.Mcp.Requests.Actions;

public sealed class DeleteCategoryAction(ContentAdministrationService content, McpAuditDetails details)
    : McpRequestAction<DeleteCategoryAction.Arguments>
{
    public sealed record Arguments(int CategoryId);

    protected override async Task<RequestPreview> PreviewAsync(Arguments arguments, CancellationToken ct)
    {
        var category = await content.GetCategoryAsync(arguments.CategoryId, ct);
        return new RequestPreview(
            $"Delete category {category.CategoryId} \"{McpText.Cut(category.Title)}\"",
            category.CategoryId.ToString(),
            [
                new("Title", category.Title, null),
                new("Description", category.Description, null),
                new("Posts in this category", category.PostCount.ToString(), null)
            ],
            category.PostCount == 0
                ? ["This cannot be undone."]
                : [$"{category.PostCount} posts lose this category. The posts stay. This cannot be undone."],
            RequestPreview.HashOf(category.Title, category.Description, category.PostCount));
    }

    protected override async Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext context, CancellationToken ct)
    {
        var old = await content.GetCategoryAsync(arguments.CategoryId, ct);
        details.Summary = $"Delete category {old.CategoryId}";
        details.Before = new { old.Title, old.Description, old.PostCount };
        if (!await content.DeleteCategoryAsync(old.CategoryId, ct))
            throw new KeyNotFoundException($"There is no category {old.CategoryId}.");
        return new RequestOutcome(new { deletedCategoryId = old.CategoryId });
    }
}
