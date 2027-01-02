using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BlazorBlogs.Mcp;

/// <summary>A new token. <see cref="Token"/> is shown once and never stored.</summary>
public sealed record McpTokenCreated(Guid TokenId, string Token, DateTime ExpiresUtc);

public sealed record McpTokenInfo(
    Guid TokenId,
    string Name,
    string Prefix,
    McpAccess Access,
    string UserName,
    DateTime CreatedUtc,
    DateTime ExpiresUtc,
    DateTime? LastUsedUtc,
    DateTime? RevokedUtc);

/// <summary>The result of a check. <see cref="FailureReason"/> is for the server log only.</summary>
public sealed record McpTokenValidation(McpAccessToken Token, ApplicationUser User, string FailureReason);

public sealed partial class McpTokenService(
    BlazorBlogsContext context,
    UserManager<ApplicationUser> users,
    TimeProvider time)
{
    public const int MaxNameLength = 100;
    public static readonly IReadOnlyList<int> AllowedDays = [30, 90, 365];

    private const string TokenStart = "bbmcp_";

    public async Task<McpTokenCreated> CreateAsync(
        string userId,
        string name,
        McpAccess access,
        int days,
        CancellationToken ct = default)
    {
        name = name?.Trim() ?? "";
        if (name.Length is 0 or > MaxNameLength)
            throw new ArgumentException($"Enter a name of at most {MaxNameLength} characters.", nameof(name));
        if (!AllowedDays.Contains(days))
            throw new ArgumentOutOfRangeException(nameof(days), "A token is valid for 30, 90 or 365 days.");

        var token = TokenStart + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var now = time.GetUtcNow().UtcDateTime;
        var row = new McpAccessToken
        {
            TokenId = Guid.NewGuid(),
            UserId = userId,
            Name = name,
            TokenHash = Hash(token),
            Prefix = token[..(TokenStart.Length + 6)],
            Access = access.ToString(),
            CreatedUtc = now,
            ExpiresUtc = now.AddDays(days)
        };
        context.McpAccessTokens.Add(row);
        await context.SaveChangesAsync(ct);
        return new McpTokenCreated(row.TokenId, token, row.ExpiresUtc);
    }

    public async Task<IReadOnlyList<McpTokenInfo>> ListAsync(CancellationToken ct = default)
    {
        var tokens = await context.McpAccessTokens.AsNoTracking()
            .OrderByDescending(x => x.CreatedUtc)
            .ToListAsync(ct);
        var userIds = tokens.Select(x => x.UserId).Distinct().ToList();
        var names = await users.Users.AsNoTracking()
            .Where(x => userIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.UserName, ct);

        return tokens.Select(x => new McpTokenInfo(
            x.TokenId,
            x.Name,
            x.Prefix,
            ParseAccess(x.Access),
            names.GetValueOrDefault(x.UserId),
            McpTime.Utc(x.CreatedUtc),
            McpTime.Utc(x.ExpiresUtc),
            McpTime.Utc(x.LastUsedUtc),
            McpTime.Utc(x.RevokedUtc))).ToList();
    }

    /// <summary>Revokes a token and cancels what it has asked for and nobody has finished.</summary>
    /// <returns>False if the token does not exist.</returns>
    public async Task<bool> RevokeAsync(Guid tokenId, CancellationToken ct = default)
    {
        var token = await context.McpAccessTokens.SingleOrDefaultAsync(x => x.TokenId == tokenId, ct);
        if (token is null)
            return false;

        // Saved on its own and first: from here on the token does not work any more
        token.RevokedUtc ??= time.GetUtcNow().UtcDateTime;
        await context.SaveChangesAsync(ct);

        await CancelWaitingAsync(tokenId, ct);
        return true;
    }

    public async Task<McpTokenValidation> ValidateAsync(string token, CancellationToken ct = default)
    {
        if (!HasTokenFormat(token))
            return Invalid("wrong format");

        var hash = Hash(token);
        var row = await context.McpAccessTokens.SingleOrDefaultAsync(x => x.TokenHash == hash, ct);
        if (row is null)
            return Invalid("unknown token");

        var now = time.GetUtcNow().UtcDateTime;
        if (row.RevokedUtc is not null)
            return Invalid("revoked", row);
        if (row.ExpiresUtc <= now)
            return Invalid("expired", row);

        var user = await users.FindByIdAsync(row.UserId);
        if (user is null)
            return Invalid("the user no longer exists", row);
        if (await users.IsLockedOutAsync(user))
            return Invalid("the user is locked out", row);
        if (!user.EmailConfirmed)
            return Invalid("the user cannot sign in", row);
        if (!await users.IsInRoleAsync(user, UserAdministrationService.AdministratorsRole))
            return Invalid("the user is not an administrator", row);

        if (row.LastUsedUtc is null || now - row.LastUsedUtc >= TimeSpan.FromMinutes(1))
        {
            row.LastUsedUtc = now;
            try
            {
                await context.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Invalid("the token was deleted", row);
            }
        }

        return new McpTokenValidation(row, user, null);
    }

    public static bool HasTokenFormat(string token) => token is not null && TokenFormat().IsMatch(token);

    public static McpAccess ParseAccess(string value) =>
        // An unknown value must not give more rights
        value == nameof(McpAccess.Full) ? McpAccess.Full : McpAccess.ReadOnly;

    private async Task CancelWaitingAsync(Guid tokenId, CancellationToken ct)
    {
        // An administrator may decide at the same moment. Then the save fails, and the
        // next round only sees what is still waiting.
        for (var attempt = 0; ; attempt++)
        {
            var now = time.GetUtcNow().UtcDateTime;
            var requests = await context.McpRequests
                .Where(x => x.TokenId == tokenId
                    && (x.Status == McpStatus.Waiting || x.Status == McpStatus.Approved)
                    && x.ExpiresUtc > now)
                .ToListAsync(ct);
            foreach (var request in requests)
            {
                request.Status = McpStatus.Cancelled;
                request.FinishedUtc = now;
                request.Error = "The access token was revoked.";
            }

            var uploads = await context.McpUploads
                .Where(x => x.TokenId == tokenId && x.Status == McpStatus.Waiting && x.ExpiresUtc > now)
                .ToListAsync(ct);
            foreach (var upload in uploads)
            {
                upload.Status = McpStatus.Cancelled;
                upload.FinishedUtc = now;
                upload.Error = "The access token was revoked.";
            }

            try
            {
                await context.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateConcurrencyException) when (attempt < 5)
            {
                context.ChangeTracker.Clear();
            }
        }
    }

    private static McpTokenValidation Invalid(string reason, McpAccessToken token = null) => new(token, null, reason);

    private static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(token)));

    [GeneratedRegex(@"\Abbmcp_[A-Za-z0-9_-]{43}\z", RegexOptions.CultureInvariant)]
    private static partial Regex TokenFormat();
}
