using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace BlazorBlogs.Mcp.Requests.Actions;

public sealed class CreateUserAction(UserAdministrationService users, McpAuditDetails details)
    : McpRequestAction<CreateUserAction.Arguments>
{
    public sealed record Arguments(
        string UserName,
        string Email,
        string DisplayName,
        bool? EmailConfirmed,
        bool? NewsletterSubscriber,
        bool? IsAdministrator);

    protected override async Task<RequestPreview> PreviewAsync(Arguments arguments, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(arguments.UserName) || arguments.UserName.Length > UserRequests.MaxLength)
            throw ContentAdministrationService.Invalid("userName must have 1 to 256 characters.", "userName");
        if (arguments.Email is null)
            throw ContentAdministrationService.Invalid("email is needed.", "email");
        var patch = ToPatch(arguments);
        UserRequests.Check(patch);
        if (await users.FindProblemAsync(null, arguments.UserName, patch, ct) is string problem)
            throw new McpToolException(McpErrors.Conflict, problem);

        var warnings = new List<string>
        {
            arguments.EmailConfirmed == true
                ? "The account has no password. The person sets one with \"Forgot your password?\"."
                : "The account has no password, and the address is not confirmed. The person cannot sign in until you change that on the Users page."
        };
        warnings.AddRange(UserRequests.GetWarnings(patch, null));
        return new RequestPreview(
            $"Create user {UserRequests.GetName(arguments.UserName)}{(arguments.IsAdministrator == true ? " as an administrator" : "")}",
            null,
            [
                new("User name", null, arguments.UserName),
                new("Email address", null, arguments.Email),
                new("Display name", null, arguments.DisplayName ?? ""),
                new("Address confirmed", null, (arguments.EmailConfirmed ?? false).ToString()),
                new("Newsletter", null, (arguments.NewsletterSubscriber ?? false).ToString()),
                new("Administrator", null, (arguments.IsAdministrator ?? false).ToString())
            ],
            warnings,
            RequestPreview.NoState);
    }

    protected override async Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext context, CancellationToken ct)
    {
        details.Summary = "Create a user";
        var result = await users.CreateAsync(arguments.UserName, ToPatch(arguments), null);
        details.TargetId = result.UserId;
        details.Summary = $"Create user {result.UserId}";
        return UserRequests.GetOutcome(result);
    }

    private static UserPatch ToPatch(Arguments arguments) => new(
        arguments.Email,
        arguments.DisplayName,
        arguments.EmailConfirmed,
        arguments.NewsletterSubscriber,
        arguments.IsAdministrator);
}

public sealed class UpdateUserAction(UserAdministrationService users, McpAuditDetails details)
    : McpRequestAction<UpdateUserAction.Arguments>
{
    public sealed record Arguments(
        string UserId,
        string Email,
        string DisplayName,
        bool? EmailConfirmed,
        bool? NewsletterSubscriber,
        bool? IsAdministrator);

    protected override async Task<RequestPreview> PreviewAsync(Arguments arguments, CancellationToken ct)
    {
        var user = (await UserRequests.GetAsync(users, arguments.UserId)).User;
        var patch = ToPatch(arguments);
        UserRequests.Check(patch);

        var changes = new List<RequestChange>();
        void Add(string label, string before, string after)
        {
            if (after is not null)
                changes.Add(new(label, before, after));
        }

        Add("Email address", user.Email, arguments.Email);
        Add("Display name", user.DisplayName, arguments.DisplayName);
        Add("Address confirmed", user.EmailConfirmed.ToString(), arguments.EmailConfirmed?.ToString());
        Add("Newsletter", user.NewsletterSubscriber.ToString(), arguments.NewsletterSubscriber?.ToString());
        Add("Administrator", user.IsAdministrator.ToString(), arguments.IsAdministrator?.ToString());
        if (changes.Count == 0)
            throw new McpToolException(McpErrors.ValidationFailed, "Send at least one value to change.");
        if (await users.FindProblemAsync(user.UserId, null, patch, ct) is string problem)
            throw new McpToolException(McpErrors.Conflict, problem);

        return new RequestPreview(
            $"Change user {UserRequests.GetName(user.UserName)}: {string.Join(", ", changes.Select(x => x.Label))}",
            user.UserId,
            [new("User name", user.UserName, null), .. changes],
            UserRequests.GetWarnings(patch, user),
            UserRequests.GetHash(user));
    }

    protected override async Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext context, CancellationToken ct)
    {
        details.Summary = $"Change user {arguments.UserId}";
        return UserRequests.GetOutcome(await users.UpdateAsync(
            arguments.UserId, ToPatch(arguments), ct, user => context.CheckState(UserRequests.GetHash(user))));
    }

    private static UserPatch ToPatch(Arguments arguments) => new(
        arguments.Email,
        arguments.DisplayName,
        arguments.EmailConfirmed,
        arguments.NewsletterSubscriber,
        arguments.IsAdministrator);
}

public sealed class DeleteUserAction(UserAdministrationService users, BlazorBlogsContext context, McpAuditDetails details)
    : McpRequestAction<DeleteUserAction.Arguments>
{
    public sealed record Arguments(string UserId);

    protected override async Task<RequestPreview> PreviewAsync(Arguments arguments, CancellationToken ct)
    {
        var (user, _, _, isLastAdministrator) = await UserRequests.GetAsync(users, arguments.UserId);
        if (isLastAdministrator)
            throw new McpToolException(McpErrors.Conflict, UserAdministrationService.LastAdministratorError);

        var (posts, purchases) = await UserRequests.CountAsync(context, user, ct);
        return new RequestPreview(
            $"Delete user {UserRequests.GetName(user.UserName)}",
            user.UserId,
            [
                new("User name", user.UserName, null),
                new("Email address", user.Email, null),
                new("Display name", user.DisplayName, null),
                new("Administrator", user.IsAdministrator.ToString(), null),
                new("Posts", posts.ToString(), null),
                new("Purchases", purchases.ToString(), null)
            ],
            ["The account is deleted. Posts and purchases stay. This cannot be undone."],
            UserRequests.GetHash(user));
    }

    protected override async Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext context, CancellationToken ct)
    {
        details.Summary = $"Delete user {arguments.UserId}";
        // As on the Users page
        if (arguments.UserId == context.ApproverUserId)
            throw new McpToolException(McpErrors.Conflict, "You cannot delete your own account here. Another administrator can.");
        return UserRequests.GetOutcome(await users.DeleteAsync(
            arguments.UserId, ct, user => context.CheckState(UserRequests.GetHash(user))));
    }
}

/// <summary>What the three actions for users and the tool get_user share.</summary>
internal static class UserRequests
{
    /// <summary>The size of the columns.</summary>
    public const int MaxLength = 256;

    public static async Task<UserDetails> GetAsync(UserAdministrationService users, string userId) =>
        (string.IsNullOrWhiteSpace(userId) ? null : await users.GetAsync(userId))
        ?? throw new KeyNotFoundException("There is no such user.");

    /// <summary>A user name for a summary. Many people use their address as user name.</summary>
    public static string GetName(string userName) => $"\"{McpText.Cut(McpText.HideAddress(userName))}\"";

    public static string GetHash(UserSummary user) => RequestPreview.HashOf(
        user.UserName, user.Email, user.DisplayName, user.EmailConfirmed, user.NewsletterSubscriber, user.IsAdministrator);

    public static async Task<(int Posts, int Purchases)> CountAsync(BlazorBlogsContext context, UserSummary user, CancellationToken ct) => (
        await context.Blogs.CountAsync(x => x.BlogUserName == user.UserName, ct),
        await context.FilePurchases.CountAsync(x => x.UserId == user.UserId, ct));

    public static void Check(UserPatch patch)
    {
        if (patch.Email is not null && !SettingsUpdateService.IsEmailAddress(patch.Email))
            throw ContentAdministrationService.Invalid("email must be an email address.", "email");
        if (patch.DisplayName is not null && (patch.DisplayName.Length > MaxLength || patch.DisplayName.Any(char.IsControl)))
            throw ContentAdministrationService.Invalid("displayName can have up to 256 characters in one line.", "displayName");
    }

    /// <param name="old">Null for a new user.</param>
    public static IReadOnlyList<string> GetWarnings(UserPatch patch, UserSummary old)
    {
        var warnings = new List<string>();
        if (patch.IsAdministrator == true && old?.IsAdministrator != true)
            warnings.Add("An administrator can change everything on this site, and can approve requests.");
        if (old is not null && patch.Email is not null && patch.Email != old.Email)
            warnings.Add("Whoever reads the new address can set a new password and sign in as this user.");
        if (old?.EmailConfirmed == true && patch.EmailConfirmed == false)
            warnings.Add("This user can no longer sign in.");
        if (patch.NewsletterSubscriber == true && old?.NewsletterSubscriber != true)
            warnings.Add("This person gets all newsletters. Check that they agreed.");
        return warnings;
    }

    /// <summary>The steps are separate saves, so a failed change says which of them are saved.</summary>
    public static RequestOutcome GetOutcome(UserChangeResult result)
    {
        if (result.Succeeded)
            return new RequestOutcome(new { userId = result.UserId, applied = result.Applied });

        var applied = result.Applied.Count == 0 ? "" : $" Already saved: {string.Join(", ", result.Applied)}.";
        throw new McpToolException(
            result.Error == UserAdministrationService.UserNotFoundError ? McpErrors.NotFound : McpErrors.Conflict,
            result.Error + applied);
    }
}
