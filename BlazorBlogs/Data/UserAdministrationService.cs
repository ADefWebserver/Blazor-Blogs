using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BlazorBlogs.Data;

/// <summary>Values to change on a user. Null leaves a value as it is.</summary>
public sealed record UserPatch(
    string Email,
    string DisplayName,
    bool? EmailConfirmed,
    bool? NewsletterSubscriber,
    bool? IsAdministrator);

/// <summary>
/// The outcome of a change. <see cref="Applied"/> names the steps that are already saved
/// ("account", "subscription", "role"), because they are separate saves.
/// </summary>
public sealed record UserChangeResult(
    bool Succeeded,
    string UserId,
    string Error,
    IReadOnlyList<string> Applied);

public sealed record UserSummary(
    string UserId,
    string UserName,
    string Email,
    string DisplayName,
    bool IsAdministrator,
    bool EmailConfirmed,
    bool NewsletterSubscriber);

public sealed record UserDetails(
    UserSummary User,
    bool HasPassword,
    bool IsLockedOut,
    bool IsLastAdministrator);

/// <summary>
/// Creates, changes and deletes accounts for the Users page, and deletes the own account.
/// It refuses every change that would leave the site without an administrator who can sign
/// in: when no administrator exists, the installation wizard lets any visitor create one.
/// </summary>
/// <remarks>
/// Every operation uses its own scope. A Blazor circuit keeps one UserManager for as long
/// as the page is open, and that UserManager returns users and roles it loaded earlier,
/// so a check on it could miss what another administrator has changed since.
/// </remarks>
public sealed class UserAdministrationService(IServiceScopeFactory scopes)
{
    public const string AdministratorsRole = "Administrators";

    public const string LastAdministratorError =
        "This account is the last administrator. First give the Administrators role to " +
        "another user with a confirmed email address.";

    public const string UserNotFoundError = "This user no longer exists.";

    // The check and the change must happen together. Otherwise two administrators could
    // remove each other at the same moment.
    private static readonly SemaphoreSlim ChangeLock = new(1, 1);

    public async Task<UserDetails> GetAsync(string userId)
    {
        await using var scope = scopes.CreateAsyncScope();
        var users = GetUserManager(scope);

        var user = await users.FindByIdAsync(userId);
        if (user is null)
            return null;

        return new UserDetails(
            GetSummary(user, await users.IsInRoleAsync(user, AdministratorsRole)),
            await users.HasPasswordAsync(user),
            await users.IsLockedOutAsync(user),
            await IsLastAdministratorAsync(users, user.Id));
    }

    /// <summary>
    /// True if the user has the role and can sign in, read from the database. A sign-in
    /// cookie still says "administrator" for a while after the role is taken away.
    /// </summary>
    public async Task<bool> IsActiveAdministratorAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(userId))
            return false;

        await using var scope = scopes.CreateAsyncScope();
        var users = GetUserManager(scope);

        var user = await users.FindByIdAsync(userId);
        return user is not null
            && user.EmailConfirmed
            && !await users.IsLockedOutAsync(user)
            && await users.IsInRoleAsync(user, AdministratorsRole);
    }

    /// <param name="search">A part of the user name, the address or the display name.</param>
    public async Task<PagedResult<UserSummary>> ListAsync(
        string search,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var users = GetUserManager(scope);

        var rows = users.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            search = search.Trim().ToLowerInvariant();
            rows = rows.Where(x => x.UserName.ToLower().Contains(search)
                || x.Email.ToLower().Contains(search)
                || x.DisplayName.ToLower().Contains(search));
        }

        var items = await rows
            .OrderBy(x => x.UserName)
            .ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        var administrators = (await users.GetUsersInRoleAsync(AdministratorsRole))
            .Select(x => x.Id)
            .ToHashSet();
        return new PagedResult<UserSummary>(
            items.Select(x => GetSummary(x, administrators.Contains(x.Id))).ToList(),
            page,
            pageSize,
            await rows.CountAsync(cancellationToken));
    }

    /// <summary>
    /// Why a change would be refused, or null. Changes nothing. It is stricter than saving:
    /// two users with the same address could not reset their passwords.
    /// </summary>
    /// <param name="userId">Null for a new user.</param>
    /// <param name="userName">Only for a new user.</param>
    public async Task<string> FindProblemAsync(
        string userId,
        string userName,
        UserPatch patch,
        CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var users = GetUserManager(scope);

        var user = userId is null
            ? new ApplicationUser { UserName = userName }
            : await users.FindByIdAsync(userId);
        if (user is null)
            return UserNotFoundError;
        if (userId is not null && await RemovesLastAdministratorAsync(users, user, patch))
            return LastAdministratorError;

        if (patch.Email is not null)
        {
            var normalized = users.NormalizeEmail(patch.Email);
            if (await users.Users.AnyAsync(
                x => x.NormalizedEmail == normalized && x.Id != user.Id,
                cancellationToken))
                return "Another user has this email address.";
        }

        foreach (var validator in users.UserValidators)
        {
            var result = await validator.ValidateAsync(users, user);
            if (!result.Succeeded)
                return GetErrors(result);
        }

        return null;
    }

    /// <param name="password">Null creates an account without a password.</param>
    public async Task<UserChangeResult> CreateAsync(
        string userName,
        UserPatch values,
        string password)
    {
        await using var scope = scopes.CreateAsyncScope();
        var users = GetUserManager(scope);
        var applied = new List<string>();

        var user = new ApplicationUser
        {
            UserName = userName,
            Email = values.Email,
            DisplayName = values.DisplayName,
            EmailConfirmed = values.EmailConfirmed ?? false,
            NewsletterSubscriber = values.NewsletterSubscriber ?? false
        };

        var created = password is null
            ? await users.CreateAsync(user)
            : await users.CreateAsync(user, password);
        if (!created.Succeeded)
            return Failed(null, created, applied);
        applied.Add("account");

        // The choice is saved with the account, so log it before a later step can fail.
        if (user.NewsletterSubscriber)
        {
            await LogSubscriptionAsync(scope, user);
            applied.Add("subscription");
        }

        if (values.IsAdministrator == true)
        {
            var added = await users.AddToRoleAsync(user, AdministratorsRole);
            if (!added.Succeeded)
                return Failed(user.Id, added, applied);
            applied.Add("role");
        }

        return new UserChangeResult(true, user.Id, null, applied);
    }

    /// <param name="beforeSave">
    /// Gets the stored user. If it throws, nothing is changed. Saving fails if the account
    /// was changed after this.
    /// </param>
    public async Task<UserChangeResult> UpdateAsync(
        string userId,
        UserPatch patch,
        CancellationToken cancellationToken = default,
        Action<UserSummary> beforeSave = null)
    {
        await ChangeLock.WaitAsync(cancellationToken);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var users = GetUserManager(scope);
            var applied = new List<string>();

            var user = await users.FindByIdAsync(userId);
            if (user is null)
                return Refused(userId, UserNotFoundError);

            var isAdministrator = await users.IsInRoleAsync(user, AdministratorsRole);
            beforeSave?.Invoke(GetSummary(user, isAdministrator));

            if (await RemovesLastAdministratorAsync(users, user, patch))
                return Refused(userId, LastAdministratorError);

            var subscriptionChanged = patch.NewsletterSubscriber is bool subscribed
                && subscribed != user.NewsletterSubscriber;

            user.Email = patch.Email ?? user.Email;
            user.DisplayName = patch.DisplayName ?? user.DisplayName;
            user.EmailConfirmed = patch.EmailConfirmed ?? user.EmailConfirmed;
            user.NewsletterSubscriber = patch.NewsletterSubscriber ?? user.NewsletterSubscriber;

            var updated = await users.UpdateAsync(user);
            if (!updated.Succeeded)
                return Failed(userId, updated, applied);
            applied.Add("account");

            // The choice is saved with the account, so log it before a later step can fail.
            if (subscriptionChanged)
            {
                await LogSubscriptionAsync(scope, user);
                applied.Add("subscription");
            }

            if (patch.IsAdministrator is bool administrator && administrator != isAdministrator)
            {
                var roleChanged = administrator
                    ? await users.AddToRoleAsync(user, AdministratorsRole)
                    : await users.RemoveFromRoleAsync(user, AdministratorsRole);
                if (!roleChanged.Succeeded)
                    return Failed(userId, roleChanged, applied);
                applied.Add("role");
            }

            return new UserChangeResult(true, userId, null, applied);
        }
        finally
        {
            ChangeLock.Release();
        }
    }

    public async Task<UserChangeResult> SetPasswordAsync(string userId, string password)
    {
        await using var scope = scopes.CreateAsyncScope();
        var users = GetUserManager(scope);

        var user = await users.FindByIdAsync(userId);
        if (user is null)
            return Refused(userId, UserNotFoundError);

        var token = await users.GeneratePasswordResetTokenAsync(user);
        var reset = await users.ResetPasswordAsync(user, token, password);
        return reset.Succeeded
            ? new UserChangeResult(true, userId, null, ["account"])
            : Failed(userId, reset, []);
    }

    /// <param name="beforeDelete">
    /// Gets the stored user. If it throws, nothing is deleted. Deleting fails if the account
    /// was changed after this.
    /// </param>
    public async Task<UserChangeResult> DeleteAsync(
        string userId,
        CancellationToken cancellationToken = default,
        Action<UserSummary> beforeDelete = null)
    {
        await ChangeLock.WaitAsync(cancellationToken);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var users = GetUserManager(scope);

            var user = await users.FindByIdAsync(userId);
            if (user is null)
                return Refused(userId, UserNotFoundError);

            beforeDelete?.Invoke(GetSummary(user, await users.IsInRoleAsync(user, AdministratorsRole)));

            if (await IsLastAdministratorAsync(users, user.Id))
                return Refused(userId, LastAdministratorError);

            var deleted = await users.DeleteAsync(user);
            return deleted.Succeeded
                ? new UserChangeResult(true, userId, null, ["account"])
                : Failed(userId, deleted, []);
        }
        finally
        {
            ChangeLock.Release();
        }
    }

    private static async Task<bool> RemovesLastAdministratorAsync(
        UserManager<ApplicationUser> users,
        ApplicationUser user,
        UserPatch patch)
    {
        var losesRole = patch.IsAdministrator == false;
        // An account without a confirmed address cannot sign in.
        var losesSignIn = user.EmailConfirmed && patch.EmailConfirmed == false;
        return (losesRole || losesSignIn) && await IsLastAdministratorAsync(users, user.Id);
    }

    // True when the user is an administrator and no other administrator can sign in.
    private static async Task<bool> IsLastAdministratorAsync(
        UserManager<ApplicationUser> users,
        string userId)
    {
        var administrators = await users.GetUsersInRoleAsync(AdministratorsRole);
        return administrators.Any(x => x.Id == userId)
            && !administrators.Any(x => x.Id != userId && x.EmailConfirmed);
    }

    private static Task LogSubscriptionAsync(AsyncServiceScope scope, ApplicationUser user) =>
        scope.ServiceProvider
            .GetRequiredService<NewsletterSubscriptionService>()
            .LogSourceAsync(user.Id, "Admin", user.NewsletterSubscriber);

    private static UserSummary GetSummary(ApplicationUser user, bool isAdministrator) => new(
        user.Id,
        user.UserName,
        user.Email,
        user.DisplayName,
        isAdministrator,
        user.EmailConfirmed,
        user.NewsletterSubscriber);

    private static UserManager<ApplicationUser> GetUserManager(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

    private static UserChangeResult Refused(string userId, string error) =>
        new(false, userId, error, []);

    private static UserChangeResult Failed(
        string userId,
        IdentityResult result,
        IReadOnlyList<string> applied) =>
        new(false, userId, GetErrors(result), applied);

    private static string GetErrors(IdentityResult result) =>
        string.Join(" ", result.Errors.Select(x => x.Description));
}
