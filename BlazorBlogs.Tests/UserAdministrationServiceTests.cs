using System.Text.RegularExpressions;
using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlazorBlogs.Tests;

public sealed class UserAdministrationServiceTests
{
    private const string Role = UserAdministrationService.AdministratorsRole;
    // Generated, so that secret scanners have nothing to report.
    private static readonly string Password = NewPassword();

    private static readonly UserPatch NoChange = new(null, null, null, null, null);

    [Fact]
    public async Task Delete_RefusesTheLastAdministrator()
    {
        await using var site = await TestSite.CreateAsync();
        var admin = await site.AddUserAsync("admin", administrator: true);
        await site.AddUserAsync("reader");

        var result = await site.Service.DeleteAsync(admin);

        AssertRefused(result);
        Assert.Equal(["admin"], await site.AdministratorNamesAsync());
    }

    [Fact]
    public async Task Update_RefusesToTakeTheRoleFromTheLastAdministratorAndSavesNothing()
    {
        await using var site = await TestSite.CreateAsync();
        var admin = await site.AddUserAsync("admin", administrator: true);

        var result = await site.Service.UpdateAsync(
            admin,
            NoChange with { DisplayName = "Changed", IsAdministrator = false });

        AssertRefused(result);
        var details = await site.Service.GetAsync(admin);
        Assert.True(details.User.IsAdministrator);
        Assert.Equal("admin", details.User.DisplayName);
    }

    [Fact]
    public async Task Update_RefusesToUnconfirmTheLastAdministrator()
    {
        await using var site = await TestSite.CreateAsync();
        var admin = await site.AddUserAsync("admin", administrator: true);

        var result = await site.Service.UpdateAsync(admin, NoChange with { EmailConfirmed = false });

        AssertRefused(result);
        Assert.True((await site.Service.GetAsync(admin)).User.EmailConfirmed);
    }

    [Fact]
    public async Task AnAdministratorWhoCannotSignIn_DoesNotCountAsAnotherAdministrator()
    {
        await using var site = await TestSite.CreateAsync();
        var admin = await site.AddUserAsync("admin", administrator: true);
        var unconfirmed = await site.AddUserAsync("unconfirmed", administrator: true, confirmed: false);

        AssertRefused(await site.Service.DeleteAsync(admin));
        AssertRefused(await site.Service.UpdateAsync(admin, NoChange with { IsAdministrator = false }));
        AssertRefused(await site.Service.UpdateAsync(admin, NoChange with { EmailConfirmed = false }));

        // The other way round is fine, because "admin" can still sign in.
        Assert.True((await site.Service.DeleteAsync(unconfirmed)).Succeeded);
    }

    [Fact]
    public async Task TheOnlyAdministrator_IsProtectedEvenWhenUnconfirmed()
    {
        // The wizard opens as soon as nobody has the role, confirmed or not.
        await using var site = await TestSite.CreateAsync();
        var admin = await site.AddUserAsync("admin", administrator: true, confirmed: false);

        AssertRefused(await site.Service.DeleteAsync(admin));
        AssertRefused(await site.Service.UpdateAsync(admin, NoChange with { IsAdministrator = false }));

        // Other edits still work, also when the page sends the unchanged "False".
        var edited = await site.Service.UpdateAsync(
            admin,
            new UserPatch("new@example.com", "New name", false, null, true));
        Assert.True(edited.Succeeded, edited.Error);
    }

    [Fact]
    public async Task AnAdministratorCanBeRemoved_WhenAnotherOneCanSignIn()
    {
        await using var site = await TestSite.CreateAsync();
        await site.AddUserAsync("first", administrator: true);
        var second = await site.AddUserAsync("second", administrator: true);
        var third = await site.AddUserAsync("third", administrator: true);

        var demoted = await site.Service.UpdateAsync(second, NoChange with { IsAdministrator = false });
        var deleted = await site.Service.DeleteAsync(third);

        Assert.True(demoted.Succeeded, demoted.Error);
        Assert.Equal(["account", "role"], demoted.Applied);
        Assert.True(deleted.Succeeded, deleted.Error);
        Assert.Equal(["first"], await site.AdministratorNamesAsync());
        Assert.Null(await site.Service.GetAsync(third));
    }

    [Fact]
    public async Task TwoAdministratorsWhoRemoveEachOther_LeaveOne()
    {
        // Repeated, because a missing lock only shows when both checks run before either change.
        for (var attempt = 0; attempt < 25; attempt++)
        {
            await using var site = await TestSite.CreateAsync();
            var first = await site.AddUserAsync("first", administrator: true);
            var second = await site.AddUserAsync("second", administrator: true);
            using var start = new Barrier(2);

            var results = await Task.WhenAll(
                Task.Run(() =>
                {
                    start.SignalAndWait();
                    return site.Service.DeleteAsync(first);
                }),
                Task.Run(() =>
                {
                    start.SignalAndWait();
                    return site.Service.UpdateAsync(second, NoChange with { IsAdministrator = false });
                }));

            Assert.Single(results, x => x.Succeeded);
            AssertRefused(Assert.Single(results, x => !x.Succeeded));
            Assert.Single(await site.AdministratorNamesAsync());
        }
    }

    [Fact]
    public async Task Get_ShowsTheStateInTheDatabaseAndTheLastAdministrator()
    {
        await using var site = await TestSite.CreateAsync();
        var admin = await site.AddUserAsync("admin", administrator: true);
        var other = await site.AddUserAsync("other");

        Assert.True((await site.Service.GetAsync(admin)).IsLastAdministrator);
        Assert.False((await site.Service.GetAsync(other)).IsLastAdministrator);

        // Changed by someone else, outside this service instance.
        await site.WithUsersAsync(async users =>
            await users.AddToRoleAsync((await users.FindByIdAsync(other))!, Role));

        Assert.True((await site.Service.GetAsync(other)).User.IsAdministrator);
        Assert.False((await site.Service.GetAsync(admin)).IsLastAdministrator);
    }

    [Fact]
    public async Task Create_SavesTheAccountTheRoleAndTheSubscription()
    {
        await using var site = await TestSite.CreateAsync();

        var result = await site.Service.CreateAsync(
            "writer",
            new UserPatch("writer@example.com", "Writer", true, true, true),
            Password);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["account", "subscription", "role"], result.Applied);
        var details = await site.Service.GetAsync(result.UserId);
        Assert.Equal(
            new UserSummary(result.UserId, "writer", "writer@example.com", "Writer", true, true, true),
            details.User);
        Assert.True(details.HasPassword);
        Assert.True(await site.PasswordWorksAsync(result.UserId, Password));
    }

    [Fact]
    public async Task Create_WithoutAPasswordMakesAnAccountWithoutOne()
    {
        await using var site = await TestSite.CreateAsync();

        var result = await site.Service.CreateAsync("writer", NoChange, null);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["account"], result.Applied);
        Assert.False((await site.Service.GetAsync(result.UserId)).HasPassword);
    }

    [Fact]
    public async Task Create_ReturnsTheReasonWhenThePasswordIsRefused()
    {
        await using var site = await TestSite.CreateAsync();

        // The Users page sends its placeholder when no password was typed.
        var result = await site.Service.CreateAsync("writer", NoChange, "*****");

        Assert.False(result.Succeeded);
        Assert.Contains("at least 6 characters", result.Error);
        Assert.Empty(result.Applied);
    }

    [Fact]
    public async Task Update_ChangesOnlyTheGivenValues()
    {
        await using var site = await TestSite.CreateAsync();
        var reader = await site.AddUserAsync("reader");

        var result = await site.Service.UpdateAsync(reader, NoChange with { DisplayName = "New name" });

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["account"], result.Applied);
        Assert.Equal(
            new UserSummary(reader, "reader", "reader@example.com", "New name", false, true, false),
            (await site.Service.GetAsync(reader)).User);
    }

    [Fact]
    public async Task Update_LogsASubscriptionOnlyWhenItChanges()
    {
        await using var site = await TestSite.CreateAsync();
        var reader = await site.AddUserAsync("reader");

        var subscribed = await site.Service.UpdateAsync(reader, NoChange with { NewsletterSubscriber = true });
        var repeated = await site.Service.UpdateAsync(reader, NoChange with { NewsletterSubscriber = true });

        Assert.Equal(["account", "subscription"], subscribed.Applied);
        Assert.Equal(["account"], repeated.Applied);
        Assert.Equal(["Newsletter subscribed via Admin"], await site.LogActionsAsync());
    }

    [Fact]
    public async Task Update_ListsWhatIsAlreadySavedWhenALaterStepFails()
    {
        await using var site = await TestSite.CreateAsync(failRoleChanges: true);
        var reader = await site.AddUserAsync("reader");

        var result = await site.Service.UpdateAsync(
            reader,
            new UserPatch(null, "New name", null, true, true));

        Assert.False(result.Succeeded);
        Assert.Equal("Simulated role failure.", result.Error);
        Assert.Equal(["account", "subscription"], result.Applied);
        Assert.Equal(["Newsletter subscribed via Admin"], await site.LogActionsAsync());
        var user = (await site.Service.GetAsync(reader)).User;
        Assert.Equal("New name", user.DisplayName);
        Assert.False(user.IsAdministrator);
    }

    [Fact]
    public async Task Create_ReturnsTheNewUserWhenTheRoleFails_SoThatThePageCanContinueWithIt()
    {
        await using var site = await TestSite.CreateAsync(failRoleChanges: true);

        var result = await site.Service.CreateAsync(
            "writer",
            NoChange with { NewsletterSubscriber = true, IsAdministrator = true },
            Password);

        Assert.False(result.Succeeded);
        Assert.Equal(["account", "subscription"], result.Applied);
        Assert.Equal("writer", (await site.Service.GetAsync(result.UserId)).User.UserName);
        Assert.Contains(
            "objUser.Id = result.UserId;",
            File.ReadAllText(Path.Combine(
                FindRepositoryRoot(), "BlazorBlogs", "Components", "Pages", "Administration.razor")));
    }

    [Fact]
    public async Task SetPassword_ReplacesThePasswordOrReturnsTheReason()
    {
        await using var site = await TestSite.CreateAsync();
        var reader = await site.AddUserAsync("reader");

        var refused = await site.Service.SetPasswordAsync(reader, "abc");
        Assert.False(refused.Succeeded);
        Assert.Contains("at least 6 characters", refused.Error);
        Assert.True(await site.PasswordWorksAsync(reader, Password));

        var other = NewPassword();
        var changed = await site.Service.SetPasswordAsync(reader, other);
        Assert.True(changed.Succeeded, changed.Error);
        Assert.True(await site.PasswordWorksAsync(reader, other));
        Assert.False(await site.PasswordWorksAsync(reader, Password));
    }

    [Fact]
    public async Task AMissingUser_IsReportedAndDoesNotBlockLaterChanges()
    {
        await using var site = await TestSite.CreateAsync();
        var reader = await site.AddUserAsync("reader");

        Assert.Null(await site.Service.GetAsync("missing"));
        foreach (var result in new[]
        {
            await site.Service.UpdateAsync("missing", NoChange),
            await site.Service.SetPasswordAsync("missing", Password),
            await site.Service.DeleteAsync("missing")
        })
        {
            Assert.False(result.Succeeded);
            Assert.Equal(UserAdministrationService.UserNotFoundError, result.Error);
        }

        Assert.True((await site.Service.DeleteAsync(reader)).Succeeded);
    }

    [Fact]
    public void Pages_RemoveUsersAndRolesOnlyThroughTheService()
    {
        var project = Path.Combine(FindRepositoryRoot(), "BlazorBlogs");
        // ExternalLogin only deletes the account it created a moment earlier.
        string[] allowed = ["UserAdministrationService.cs", "ExternalLogin.razor"];
        var bypass = new Regex(@"\b_?userManager\s*\.\s*(DeleteAsync|RemoveFromRoles?Async)\b", RegexOptions.IgnoreCase);

        var offenders = Directory
            .EnumerateFiles(project, "*.*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".razor", StringComparison.Ordinal) || path.EndsWith(".cs", StringComparison.Ordinal))
            .Where(path => !Path.GetRelativePath(project, path).Split(Path.DirectorySeparatorChar).Any(x => x is "bin" or "obj"))
            .Where(path => !allowed.Contains(Path.GetFileName(path)))
            .Where(path => bypass.IsMatch(File.ReadAllText(path)))
            .Select(Path.GetFileName);

        Assert.Empty(offenders);
    }

    // Meets the default rules: upper case, lower case, digit and symbol.
    private static string NewPassword() => $"Aa1!{Guid.NewGuid():N}";

    private static void AssertRefused(UserChangeResult result)
    {
        Assert.False(result.Succeeded);
        Assert.Equal(UserAdministrationService.LastAdministratorError, result.Error);
        Assert.Empty(result.Applied);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BlazorBlogs.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Could not locate the repository root.");
    }

    private sealed class TestSite : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;

        public UserAdministrationService Service { get; }

        private TestSite(bool failRoleChanges)
        {
            var database = Guid.NewGuid().ToString("N");
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDataProtection();
            services.AddDbContext<ApplicationDbContext>(options => options.UseInMemoryDatabase(database));
            services.AddDbContext<BlazorBlogsContext>(options => options.UseInMemoryDatabase(database + "-blog"));
            var identity = services.AddIdentityCore<ApplicationUser>()
                .AddRoles<IdentityRole>()
                .AddEntityFrameworkStores<ApplicationDbContext>()
                .AddDefaultTokenProviders();
            if (failRoleChanges)
                identity.AddUserManager<RoleFailingUserManager>();
            services.AddScoped<NewsletterSubscriptionService>();
            services.AddScoped<UserAdministrationService>();

            _provider = services.BuildServiceProvider(validateScopes: true);
            Service = new UserAdministrationService(_provider.GetRequiredService<IServiceScopeFactory>());
        }

        public static async Task<TestSite> CreateAsync(bool failRoleChanges = false)
        {
            var site = new TestSite(failRoleChanges);
            await using var scope = site._provider.CreateAsyncScope();
            await scope.ServiceProvider
                .GetRequiredService<RoleManager<IdentityRole>>()
                .CreateAsync(new IdentityRole(Role));
            return site;
        }

        public async Task<string> AddUserAsync(string name, bool administrator = false, bool confirmed = true)
        {
            var user = new ApplicationUser
            {
                UserName = name,
                DisplayName = name,
                Email = $"{name}@example.com",
                EmailConfirmed = confirmed
            };
            await WithUsersAsync(async users =>
            {
                Assert.True((await users.CreateAsync(user, Password)).Succeeded);
                if (administrator)
                    Assert.True((await users.AddToRoleAsync(user, Role)).Succeeded);
            });

            // The app maps both contexts to one table. The in-memory provider keeps them apart,
            // and the subscription log reads the address from this one.
            await using var scope = _provider.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<BlazorBlogsContext>();
            context.AspNetUsers.Add(new AspNetUsers { Id = user.Id, UserName = name, Email = user.Email });
            await context.SaveChangesAsync();
            return user.Id;
        }

        public async Task WithUsersAsync(Func<UserManager<ApplicationUser>, Task> action)
        {
            await using var scope = _provider.CreateAsyncScope();
            await action(scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());
        }

        public async Task<string[]> AdministratorNamesAsync()
        {
            string[] names = [];
            await WithUsersAsync(async users =>
                names = [.. (await users.GetUsersInRoleAsync(Role)).Select(x => x.UserName!).Order()]);
            return names;
        }

        public async Task<bool> PasswordWorksAsync(string userId, string password)
        {
            var works = false;
            await WithUsersAsync(async users =>
                works = await users.CheckPasswordAsync((await users.FindByIdAsync(userId))!, password));
            return works;
        }

        public async Task<string[]> LogActionsAsync()
        {
            await using var scope = _provider.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<BlazorBlogsContext>();
            return await context.Logs.Select(x => x.LogAction).ToArrayAsync();
        }

        public ValueTask DisposeAsync() => _provider.DisposeAsync();
    }

    private sealed class RoleFailingUserManager(
        IUserStore<ApplicationUser> store,
        Microsoft.Extensions.Options.IOptions<IdentityOptions> options,
        IPasswordHasher<ApplicationUser> passwordHasher,
        IEnumerable<IUserValidator<ApplicationUser>> userValidators,
        IEnumerable<IPasswordValidator<ApplicationUser>> passwordValidators,
        ILookupNormalizer keyNormalizer,
        IdentityErrorDescriber errors,
        IServiceProvider services,
        Microsoft.Extensions.Logging.ILogger<UserManager<ApplicationUser>> logger)
        : UserManager<ApplicationUser>(
            store, options, passwordHasher, userValidators, passwordValidators,
            keyNormalizer, errors, services, logger)
    {
        public override Task<IdentityResult> AddToRoleAsync(ApplicationUser user, string role) =>
            Task.FromResult(IdentityResult.Failed(new IdentityError { Description = "Simulated role failure." }));
    }
}
