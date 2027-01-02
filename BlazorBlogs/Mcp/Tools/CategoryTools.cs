using System.ComponentModel;
using BlazorBlogs.Data;
using BlazorBlogs.Mcp.Requests;
using ModelContextProtocol.Server;

namespace BlazorBlogs.Mcp.Tools;

[McpServerToolType]
public sealed class CategoryTools(
    McpCallerAccessor callers,
    ContentAdministrationService content,
    McpRequestSender requests,
    McpAuditService audit,
    McpAuditDetails details)
{
    [McpServerTool(Name = "list_categories", Title = "List categories", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read)]
    [Description("Lists the categories by title, 100 a page, with the number of posts and the version that update_category needs.")]
    public async Task<object> ListCategories(
        [Description("The page, from 1.")] int page = 1,
        CancellationToken ct = default)
    {
        var categories = await content.ListCategoriesAsync(page, ct);
        return new
        {
            categories = categories.Items.Select(x => ToResult(x, cut: true)),
            page = categories.Page,
            pageSize = categories.PageSize,
            total = categories.Total
        };
    }

    [McpServerTool(Name = "create_category", Title = "Create a category", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Write)]
    [Description("Creates a category. It is public at once.")]
    public async Task<object> CreateCategory(
        [Description("The title, 1 to 500 characters of plain text.")] string title,
        [Description("A description, at most 500 characters of plain text.")] string description = null,
        CancellationToken ct = default)
    {
        details.Summary = "Create a category";
        var category = await content.CreateCategoryAsync(new CategoryPatch(title, description), ct);
        details.TargetId = category.CategoryId.ToString();
        details.Summary = $"Create category {category.CategoryId}";
        return ToResult(category);
    }

    [McpServerTool(Name = "update_category", Title = "Update a category", ReadOnly = false, Destructive = true)]
    [McpToolInfo(McpToolKind.Write)]
    [Description("Changes the title or the description of a category. The change is public at once. To put a post into a category, use update_post.")]
    public async Task<object> UpdateCategory(
        [Description("The id of the category.")] int categoryId,
        [Description("The version from list_categories.")] string version,
        [Description("The new title.")] string title = null,
        [Description("The new description. Empty removes it.")] string description = null,
        CancellationToken ct = default)
    {
        var caller = await callers.GetAsync();
        details.TargetId = categoryId.ToString();
        details.Summary = $"Update category {categoryId}";
        var category = await content.UpdateCategoryAsync(
            categoryId,
            version,
            new CategoryPatch(title, description),
            async old =>
            {
                details.Before = new { old.Title, old.Description };
                await audit.SaveBeforeAsync(McpAuditSubject.From(caller), "update_category", details, ct);
            },
            ct);
        return ToResult(category);
    }

    [McpServerTool(Name = "request_delete_category", Title = "Ask to delete a category", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator to delete a category. Its posts stay. Changes nothing until the request is approved on the website.")]
    public Task<object> RequestDeleteCategory(
        [Description("The id of the category.")] int categoryId,
        [Description("Why, in 1 to 500 characters. The administrator sees it.")] string reason,
        CancellationToken ct = default) =>
        requests.AskAsync("delete_category", new { categoryId }, reason, ct);

    private static object ToResult(CategoryDetails category, bool cut = false) => new
    {
        categoryId = category.CategoryId,
        title = cut ? McpText.Cut(category.Title) : category.Title,
        description = cut ? McpText.Cut(category.Description) : category.Description,
        postCount = category.PostCount,
        version = category.Version
    };
}
