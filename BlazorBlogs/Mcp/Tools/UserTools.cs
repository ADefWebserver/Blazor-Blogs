using System.ComponentModel;
using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using BlazorBlogs.Mcp.Requests;
using BlazorBlogs.Mcp.Requests.Actions;
using ModelContextProtocol.Server;

namespace BlazorBlogs.Mcp.Tools;

[McpServerToolType]
public sealed class UserTools(
    UserAdministrationService users,
    BlazorBlogsContext context,
    McpRequestSender requests,
    McpAuditDetails details)
{
    private const int PageSize = 20;
    private const string ReasonText = "Why, in 1 to 500 characters. The administrator sees it.";

    [McpServerTool(Name = "list_users", Title = "List users", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read, PersonalData = true)]
    [Description("Lists the accounts by user name, 20 a page. Email addresses are hidden.")]
    public async Task<object> ListUsers(
        [Description("A part of the user name, the address or the display name.")] string search = null,
        [Description("The page, from 1.")] int page = 1,
        CancellationToken ct = default)
    {
        details.Summary = "List users";
        ContentAdministrationService.CheckPage(page);
        var list = await users.ListAsync(search, page, PageSize, ct);
        return new
        {
            users = list.Items.Select(x => ToResult(x, text => McpText.Cut(McpText.HideAddress(text)))),
            page = list.Page,
            pageSize = list.PageSize,
            total = list.Total
        };
    }

    [McpServerTool(Name = "get_user", Title = "Get a user", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read, PersonalData = true)]
    [Description("Returns an account with its whole address, and the number of its posts and purchases. Ask for it only if the user needs them.")]
    public async Task<object> GetUser(
        [Description("The id from list_users.")] string userId,
        CancellationToken ct = default)
    {
        details.Summary = "Read a user";
        var (user, _, isLockedOut, isLastAdministrator) = await UserRequests.GetAsync(users, userId);
        details.TargetId = user.UserId;
        details.Summary = $"Read user {user.UserId}";
        var (posts, purchases) = await UserRequests.CountAsync(context, user, ct);
        return new
        {
            user = ToResult(user, text => text),
            isLockedOut,
            isLastAdministrator,
            posts,
            purchases
        };
    }

    [McpServerTool(Name = "request_create_user", Title = "Ask to create a user", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator to create an account. It has no password: the person sets one with \"Forgot your password?\", which needs a confirmed address. Changes nothing until the request is approved on the website.")]
    public Task<object> RequestCreateUser(
        [Description("The user name, often the same as the address.")] string userName,
        [Description("The email address.")] string email,
        [Description(ReasonText)] string reason,
        [Description("The name that others see.")] string displayName = null,
        [Description("Whether the address counts as confirmed. Without it the person cannot sign in.")] bool? emailConfirmed = null,
        [Description("Whether the person gets the newsletters. Only if they agreed.")] bool? newsletterSubscriber = null,
        [Description("Whether the person can administer the whole site.")] bool? isAdministrator = null,
        CancellationToken ct = default) =>
        requests.AskAsync(
            "create_user",
            new { userName, email, displayName, emailConfirmed, newsletterSubscriber, isAdministrator },
            reason,
            ct);

    [McpServerTool(Name = "request_update_user", Title = "Ask to change a user", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator to change an account. Send only what changes. Passwords are set on the Users page. Changes nothing until the request is approved on the website.")]
    public Task<object> RequestUpdateUser(
        [Description("The id from list_users.")] string userId,
        [Description(ReasonText)] string reason,
        [Description("The new email address.")] string email = null,
        [Description("The name that others see.")] string displayName = null,
        [Description("Whether the address counts as confirmed. Without it the person cannot sign in.")] bool? emailConfirmed = null,
        [Description("Whether the person gets the newsletters. Only if they agreed.")] bool? newsletterSubscriber = null,
        [Description("Whether the person can administer the whole site.")] bool? isAdministrator = null,
        CancellationToken ct = default) =>
        requests.AskAsync(
            "update_user",
            new { userId, email, displayName, emailConfirmed, newsletterSubscriber, isAdministrator },
            reason,
            ct);

    [McpServerTool(Name = "request_delete_user", Title = "Ask to delete a user", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator to delete an account. Changes nothing until the request is approved on the website.")]
    public Task<object> RequestDeleteUser(
        [Description("The id from list_users.")] string userId,
        [Description(ReasonText)] string reason,
        CancellationToken ct = default) =>
        requests.AskAsync("delete_user", new { userId }, reason, ct);

    private static object ToResult(UserSummary user, Func<string, string> show) => new
    {
        userId = user.UserId,
        isAdministrator = user.IsAdministrator,
        emailConfirmed = user.EmailConfirmed,
        newsletterSubscriber = user.NewsletterSubscriber,
        // Visitors choose these when they register
        untrusted = new
        {
            userName = show(user.UserName),
            email = show(user.Email),
            displayName = show(user.DisplayName)
        }
    };
}
