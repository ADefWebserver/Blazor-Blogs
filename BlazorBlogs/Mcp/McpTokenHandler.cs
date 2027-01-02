using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using BlazorBlogs.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace BlazorBlogs.Mcp;

/// <summary>
/// Signs in a request to /mcp with an access token. All checks of the endpoint are here,
/// because the framework runs authentication before the middleware in Program.cs. Nothing
/// is cached, so that a revoked token or a lost role counts for the next request.
/// </summary>
public sealed class McpTokenHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IOptionsMonitor<McpOptions> mcpOptions,
    IServiceScopeFactory scopes,
    IWebHostEnvironment environment,
    McpRateLimits limits)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "McpToken";
    public static readonly TimeSpan DatabaseTimeout = TimeSpan.FromSeconds(10);

    private sealed record Refusal(int Status, string Code, string Message, int? RetryAfterSeconds = null);

    private Refusal _refusal;

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var settings = mcpOptions.CurrentValue;
        if (settings.Disabled)
            return Refuse(Disabled());

        if (!Request.IsHttps && !IsLocalDevelopment())
            return Refuse(new(403, "https_required", "Use the https address of this site."));

        if (!HasOwnOriginOrNone())
            return Refuse(new(403, "origin_not_allowed", "Calls from pages of other websites are not allowed."));

        var token = ReadBearerToken();
        if (!McpTokenService.HasTokenFormat(token))
            return Refuse(Unauthorized());

        (Refusal Refusal, McpTokenValidation Validation) check;
        try
        {
            // The check has its own scope: if it takes too long, it may still end later
            check = await CheckDatabaseAsync(token).WaitAsync(DatabaseTimeout, Context.RequestAborted);
        }
        catch (Exception ex) when (!Context.RequestAborted.IsCancellationRequested)
        {
            Logger.LogWarning(ex, "The access token could not be checked, because the database is not available.");
            return Refuse(new(503, "unavailable", "The database of this site does not answer. Try again later.", 30));
        }

        if (check.Refusal is not null)
            return Refuse(check.Refusal);

        var validation = check.Validation;
        if (validation.FailureReason is not null)
        {
            Logger.LogWarning(
                "Access token {TokenId} was refused: {Reason}.",
                validation.Token?.TokenId,
                validation.FailureReason);
            return Refuse(Unauthorized());
        }

        if (limits.TakeRequest(validation.Token.TokenId, settings.RequestsPerMinute) is int seconds)
            return Refuse(new(429, "rate_limited", $"Too many requests. Try again in {seconds} seconds.", seconds));

        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, validation.User.Id),
            new Claim(ClaimTypes.Name, validation.User.UserName ?? ""),
            new Claim(ClaimTypes.Role, UserAdministrationService.AdministratorsRole),
            new Claim(McpClaims.TokenId, validation.Token.TokenId.ToString()),
            new Claim(McpClaims.TokenName, validation.Token.Name),
            new Claim(McpClaims.Access, McpTokenService.ParseAccess(validation.Token.Access).ToString())
        ], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties) => WriteRefusalAsync();

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) => WriteRefusalAsync();

    private async Task<(Refusal, McpTokenValidation)> CheckDatabaseAsync(string token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<BlazorBlogsContext>();

        using var timeout = new CancellationTokenSource(DatabaseTimeout);
        var values = await context.Settings.AsNoTracking()
            .Where(x => x.SettingName == "VersionNumber" || x.SettingName == McpServerSetup.EnabledSetting)
            .ToDictionaryAsync(x => x.SettingName, x => x.SettingValue, StringComparer.OrdinalIgnoreCase, timeout.Token);

        if (values.GetValueOrDefault("VersionNumber") != AppSchema.CurrentVersion)
            return (new(503, "upgrade_needed", "The database of this site needs an upgrade. An administrator must open the website."), null);

        if (!bool.TryParse(values.GetValueOrDefault(McpServerSetup.EnabledSetting), out var enabled) || !enabled)
            return (Disabled(), null);

        return (null, await scope.ServiceProvider.GetRequiredService<McpTokenService>()
            .ValidateAsync(token, timeout.Token));
    }

    private AuthenticateResult Refuse(Refusal refusal)
    {
        _refusal = refusal;
        return AuthenticateResult.Fail(refusal.Code);
    }

    private async Task WriteRefusalAsync()
    {
        var refusal = _refusal ?? Unauthorized();
        Response.StatusCode = refusal.Status;
        if (refusal.Status == StatusCodes.Status401Unauthorized)
            Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
        if (refusal.RetryAfterSeconds is int seconds)
            Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Response.Headers.CacheControl = "no-store";
        await Response.WriteAsJsonAsync(new { code = refusal.Code, message = refusal.Message }, Context.RequestAborted);
    }

    private static Refusal Disabled() =>
        new(404, "disabled", "The access for assistants is turned off on this site.");

    // Never says which check failed
    private static Refusal Unauthorized() =>
        new(401, "unauthorized", "The access token is missing or not valid. Create a new one on the Assistants page of the website.");

    private bool IsLocalDevelopment() =>
        environment.IsDevelopment()
        && Context.Connection.RemoteIpAddress is IPAddress address
        && IPAddress.IsLoopback(address);

    private bool HasOwnOriginOrNone()
    {
        var origins = Request.Headers.Origin;
        if (origins.Count == 0)
            return true;

        return origins.Count == 1
            && Uri.TryCreate(origins[0], UriKind.Absolute, out var origin)
            && Uri.TryCreate($"{Request.Scheme}://{Request.Host}", UriKind.Absolute, out var own)
            && Uri.Compare(origin, own, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;
    }

    private string ReadBearerToken()
    {
        const string start = "Bearer ";
        var values = Request.Headers[HeaderNames.Authorization];
        return values.Count == 1 && values[0].StartsWith(start, StringComparison.OrdinalIgnoreCase)
            ? values[0][start.Length..].Trim()
            : null;
    }
}
