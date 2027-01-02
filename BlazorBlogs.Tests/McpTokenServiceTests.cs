using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using BlazorBlogs.Mcp;
using BlazorBlogs.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace BlazorBlogs.Tests;

public sealed class McpTokenServiceTests
{
    [Fact]
    public async Task Create_StoresOnlyTheHash()
    {
        await using var host = await McpTestHost.StartAsync();

        var created = await host.CreateTokenAsync(name: "  Laptop  ");
        var second = await host.CreateTokenAsync();

        Assert.Matches("^bbmcp_[A-Za-z0-9_-]{43}$", created.Token);
        Assert.NotEqual(created.Token, second.Token);
        var row = await host.DbAsync(x => x.McpAccessTokens.SingleAsync(t => t.TokenId == created.TokenId));
        Assert.Matches("^[0-9a-f]{64}$", row.TokenHash);
        Assert.Equal("Laptop", row.Name);
        Assert.Equal(created.Token[..12], row.Prefix);
        Assert.Equal("Full", row.Access);
        Assert.Equal(90, Math.Round((row.ExpiresUtc - row.CreatedUtc).TotalDays));
        foreach (var value in typeof(McpAccessToken).GetProperties().Select(x => x.GetValue(row)?.ToString()))
            Assert.DoesNotContain(created.Token[12..], value ?? "");
    }

    [Theory]
    [InlineData("", 90)]
    [InlineData("   ", 90)]
    [InlineData("Name", 0)]
    [InlineData("Name", 31)]
    [InlineData("Name", 3650)]
    public async Task Create_RefusesAWrongNameOrLife(string name, int days)
    {
        await using var host = await McpTestHost.StartAsync();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => host.CreateTokenAsync(name: name, days: days));

        Assert.False(await host.DbAsync(x => x.McpAccessTokens.AnyAsync()));
    }

    [Fact]
    public async Task Validate_ReturnsTheTokenAndTheUser()
    {
        await using var host = await McpTestHost.StartAsync();
        var token = await host.CreateTokenAsync(McpAccess.ReadOnly);

        var validation = await ValidateAsync(host, token.Token);

        Assert.Null(validation.FailureReason);
        Assert.Equal(host.AdministratorId, validation.User.Id);
        Assert.Equal(token.TokenId, validation.Token.TokenId);
        Assert.Equal("ReadOnly", validation.Token.Access);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(365)]
    public async Task Validate_RefusesAnExpiredToken(int days)
    {
        await using var host = await McpTestHost.StartAsync();
        var token = await host.CreateTokenAsync(days: days);

        host.Clock.Advance(TimeSpan.FromDays(days) - TimeSpan.FromMinutes(5));
        Assert.Null((await ValidateAsync(host, token.Token)).FailureReason);
        host.Clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal("expired", (await ValidateAsync(host, token.Token)).FailureReason);
    }

    [Fact]
    public async Task Revoke_WorksOnTheNextCall()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        await assistant.GetAsync("get_site_status");

        Assert.True(await RevokeAsync(host, assistant.TokenId));

        var error = await Assert.ThrowsAnyAsync<Exception>(() => assistant.CallAsync("get_site_status"));
        Assert.Contains("401", error.ToString());
        Assert.False(await RevokeAsync(host, Guid.NewGuid()));
    }

    [Fact]
    public async Task Validate_RefusesAUserWhoIsNoLongerAnActiveAdministrator()
    {
        await using var host = await McpTestHost.StartAsync();
        const string role = UserAdministrationService.AdministratorsRole;

        var demoted = await host.AddUserAsync("demoted");
        var locked = await host.AddUserAsync("locked");
        var unconfirmed = await host.AddUserAsync("unconfirmed");
        var deleted = await host.AddUserAsync("deleted");
        var tokens = new Dictionary<string, string>();
        foreach (var user in new[] { demoted, locked, unconfirmed, deleted })
            tokens[user] = (await host.CreateTokenAsync(userId: user)).Token;
        foreach (var token in tokens.Values)
            Assert.Null((await ValidateAsync(host, token)).FailureReason);

        await host.ChangeUserAsync(demoted, (users, user) => users.RemoveFromRoleAsync(user, role));
        await host.ChangeUserAsync(locked, (users, user) => users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddMinutes(15)));
        await host.ChangeUserAsync(unconfirmed, (users, user) =>
        {
            user.EmailConfirmed = false;
            return users.UpdateAsync(user);
        });
        await host.ChangeUserAsync(deleted, (users, user) => users.DeleteAsync(user));

        Assert.Equal("the user is not an administrator", (await ValidateAsync(host, tokens[demoted])).FailureReason);
        Assert.Equal("the user is locked out", (await ValidateAsync(host, tokens[locked])).FailureReason);
        Assert.Equal("the user cannot sign in", (await ValidateAsync(host, tokens[unconfirmed])).FailureReason);
        Assert.Equal("the user no longer exists", (await ValidateAsync(host, tokens[deleted])).FailureReason);
    }

    [Fact]
    public async Task LastUsed_IsWrittenAtMostOnceAMinute()
    {
        await using var host = await McpTestHost.StartAsync();
        var token = await host.CreateTokenAsync();
        async Task<DateTime?> UseAsync()
        {
            await ValidateAsync(host, token.Token);
            return (await host.DbAsync(x => x.McpAccessTokens.SingleAsync())).LastUsedUtc;
        }

        Assert.Null((await host.DbAsync(x => x.McpAccessTokens.SingleAsync())).LastUsedUtc);
        var first = await UseAsync();
        var second = await UseAsync();
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        var third = await UseAsync();

        Assert.NotNull(first);
        Assert.Equal(first, second);
        Assert.True(third > first);
    }

    [Fact]
    public async Task List_ShowsNeitherTheTokenNorItsHash()
    {
        await using var host = await McpTestHost.StartAsync();
        var created = await host.CreateTokenAsync(name: "Laptop");

        var token = Assert.Single(await host.WithAsync<McpTokenService, IReadOnlyList<McpTokenInfo>>(x => x.ListAsync()));

        Assert.Equal("Laptop", token.Name);
        Assert.Equal("admin", token.UserName);
        Assert.Equal(McpAccess.Full, token.Access);
        Assert.Equal(DateTimeKind.Utc, token.ExpiresUtc.Kind);
        Assert.DoesNotContain(created.Token, token.ToString());
        Assert.Null(typeof(McpTokenInfo).GetProperty("TokenHash"));
    }

    [Fact]
    public async Task Revoke_CancelsWhatTheTokenHasAskedFor()
    {
        await using var host = await McpTestHost.StartAsync();
        var token = await host.CreateTokenAsync();
        var other = await host.CreateTokenAsync();
        var now = DateTime.UtcNow;
        await host.AddAsync(
            Request(token.TokenId, "waiting", McpStatus.Waiting, now.AddHours(1)),
            Request(token.TokenId, "approved", McpStatus.Approved, now.AddHours(1)),
            Request(token.TokenId, "done", McpStatus.Done, now.AddHours(1)),
            Request(token.TokenId, "expired", McpStatus.Waiting, now.AddHours(-1)),
            Request(other.TokenId, "other", McpStatus.Waiting, now.AddHours(1)),
            Upload(token.TokenId, "image", McpStatus.Waiting, now.AddHours(1)),
            Upload(token.TokenId, "theme", McpStatus.Done, now.AddHours(1)),
            Upload(other.TokenId, "download", McpStatus.Waiting, now.AddHours(1)));

        await RevokeAsync(host, token.TokenId);

        var requests = await host.DbAsync(x => x.McpRequests.ToDictionaryAsync(r => r.Action, r => r.Status));
        Assert.Equal("Cancelled", requests["waiting"]);
        Assert.Equal("Cancelled", requests["approved"]);
        Assert.Equal("Done", requests["done"]);
        Assert.Equal("Waiting", requests["expired"]);
        Assert.Equal("Waiting", requests["other"]);
        var uploads = await host.DbAsync(x => x.McpUploads.ToDictionaryAsync(r => r.Kind, r => r.Status));
        Assert.Equal("Cancelled", uploads["image"]);
        Assert.Equal("Done", uploads["theme"]);
        Assert.Equal("Waiting", uploads["download"]);
    }

    private static McpRequest Request(Guid tokenId, string action, string status, DateTime expires) => new()
    {
        RequestId = Guid.NewGuid(),
        TokenId = tokenId,
        Action = action,
        Status = status,
        CreatedUtc = expires.AddHours(-24),
        ExpiresUtc = expires
    };

    private static McpUpload Upload(Guid tokenId, string kind, string status, DateTime expires) => new()
    {
        UploadId = Guid.NewGuid(),
        TokenId = tokenId,
        Kind = kind,
        Status = status,
        CreatedUtc = expires.AddHours(-1),
        ExpiresUtc = expires
    };

    private static Task<McpTokenValidation> ValidateAsync(McpTestHost host, string token) =>
        host.WithAsync<McpTokenService, McpTokenValidation>(x => x.ValidateAsync(token));

    private static Task<bool> RevokeAsync(McpTestHost host, Guid tokenId) =>
        host.WithAsync<McpTokenService, bool>(x => x.RevokeAsync(tokenId));
}
