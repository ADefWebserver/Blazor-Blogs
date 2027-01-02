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
            GetState(category, await content.GetCategoryPostIdsAsync(category.CategoryId, ct)));
    }

    protected override async Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext context, CancellationToken ct)
    {
        details.Summary = $"Delete category {arguments.CategoryId}";
        IReadOnlyList<int> postIds = [];
        var old = await content.DeleteCategoryAsync(
            arguments.CategoryId,
            async category =>
            {
                postIds = await content.GetCategoryPostIdsAsync(category.CategoryId, ct);
                context.CheckState(GetState(category, postIds));
            },
            ct);
        details.Before = new { old.Title, old.Description, postIds };
        return new RequestOutcome(new { deletedCategoryId = old.CategoryId });
    }

    // Not only the number: one post can leave the category while another one joins it
    private static string GetState(CategoryDetails category, IReadOnlyList<int> postIds) =>
        RequestPreview.HashOf(category.Title, category.Description, postIds);
}
