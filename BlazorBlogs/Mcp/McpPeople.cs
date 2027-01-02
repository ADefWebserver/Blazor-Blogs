using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace BlazorBlogs.Mcp;

/// <summary>Checks the people behind a request or an upload link, with what the database says now.</summary>
public sealed class McpPeople(IServiceScopeFactory scopes, UserAdministrationService users)
{
    /// <summary>The user name of an administrator who approves, rejects or uploads.</summary>
    /// <exception cref="McpToolException">"forbidden". The cookie still says "administrator" for a while after the role is taken away.</exception>
    public async Task<string> GetApproverAsync(string userId, CancellationToken ct)
    {
        if (!await users.IsActiveAdministratorAsync(userId, ct))
            throw new McpToolException(McpErrors.Forbidden, "You are no longer an administrator.");
        return (await users.GetAsync(userId)).User.UserName;
    }

    /// <summary>Why something that was asked with a token may no longer happen, or null.</summary>
    public async Task<string> FindAskerProblemAsync(Guid tokenId, string userId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<BlazorBlogsContext>();

        // A token that has only expired is fine: the approver decides
        var token = await context.McpAccessTokens.AsNoTracking().SingleOrDefaultAsync(x => x.TokenId == tokenId, ct);
        if (token is null || token.RevokedUtc is not null)
            return "The access token was revoked.";
        return await users.IsActiveAdministratorAsync(userId, ct)
            ? null
            : "The person who asked is no longer an administrator.";
    }
}
