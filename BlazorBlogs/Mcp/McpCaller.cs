using System.Security.Claims;
using BlazorBlogs.Data;

namespace BlazorBlogs.Mcp;

public enum McpAccess
{
    ReadOnly,
    Full
}

public static class McpClaims
{
    public const string TokenId = "mcp:token_id";
    public const string TokenName = "mcp:token_name";
    public const string Access = "mcp:access";
}

/// <summary>The administrator and the token behind a tool call.</summary>
public sealed record McpCaller(
    string UserId,
    string UserName,
    Guid TokenId,
    string TokenName,
    McpAccess Access,
    string IpAddress,
    string BaseUrl);

/// <summary>
/// Reads the caller from the request. Only tools and the tool filter use it. Services get
/// the caller as an argument, because the website calls them without a token.
/// </summary>
public sealed class McpCallerAccessor(IHttpContextAccessor http, SiteUrlService siteUrl)
{
    public async Task<McpCaller> GetAsync()
    {
        var context = http.HttpContext
            ?? throw new InvalidOperationException("A tool needs an HTTP request.");
        var user = context.User;

        return new McpCaller(
            user.FindFirstValue(ClaimTypes.NameIdentifier),
            user.FindFirstValue(ClaimTypes.Name),
            Guid.Parse(user.FindFirstValue(McpClaims.TokenId)
                ?? throw new InvalidOperationException("The request has no access token.")),
            user.FindFirstValue(McpClaims.TokenName),
            Enum.Parse<McpAccess>(user.FindFirstValue(McpClaims.Access)),
            context.Connection.RemoteIpAddress?.ToString(),
            await siteUrl.GetBaseUrlAsync(GetRequestBaseUrl(context.Request)));
    }

    public static string GetRequestBaseUrl(HttpRequest request) =>
        $"{request.Scheme}://{request.Host}{request.PathBase}";
}
