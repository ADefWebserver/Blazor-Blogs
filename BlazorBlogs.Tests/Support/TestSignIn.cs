using BlazorBlogs.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BlazorBlogs.Tests.Support;

/// <summary>Makes the sign-in cookie of a user without the sign-in page, which needs a real database.</summary>
internal static class TestSignIn
{
    public static Task<string> CreateCookieAsync(McpTestHost host, string userId) =>
        host.WithAsync<IServiceProvider, string>(async services =>
        {
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            var factory = services.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>();
            var options = services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
                .Get(IdentityConstants.ApplicationScheme);

            var principal = await factory.CreateAsync((await users.FindByIdAsync(userId))!);
            var properties = new AuthenticationProperties
            {
                IssuedUtc = host.Clock.GetUtcNow(),
                ExpiresUtc = host.Clock.GetUtcNow().AddHours(1)
            };
            var ticket = new AuthenticationTicket(principal, properties, IdentityConstants.ApplicationScheme);
            return $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";
        });
}
