using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BlazorBlogs.Data;
using BlazorBlogs.Mcp;
using BlazorBlogs.Tests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlazorBlogs.Tests;

public sealed class McpEndpointTests
{
    // The right format, but no such token. Built here, so that secret scanners have nothing to report.
    private static readonly string UnknownToken = "bbmcp_" + new string('a', 43);

    [Fact]
    public async Task HomePage_RedirectsToTheInstallWizardWithoutADatabase()
    {
        await using var host = new McpTestHost();
        using var client = host.CreateClient();

        using var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.EndsWith("installwizard/INSTALL", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task ValidToken_ListsAndCallsATool()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();

        var names = await assistant.ListToolNamesAsync();
        var status = await assistant.GetAsync("get_site_status");

        Assert.Contains("get_site_status", names);
        Assert.Equal(AppSchema.CurrentVersion, status.GetProperty("version").GetString());
        Assert.Equal("https://localhost/", status.GetProperty("siteUrl").GetString());
        Assert.Equal("blazor-blogs", assistant.Client.ServerInfo?.Name);
        Assert.Contains("request_", assistant.Client.ServerInstructions);
    }

    [Theory]
    [InlineData("GET", true)]
    [InlineData("DELETE", true)]
    [InlineData("GET", false)]
    [InlineData("DELETE", false)]
    public async Task OtherMethods_Answer405ForEverybody(string method, bool enabled)
    {
        await using var host = new McpTestHost(new() { ["Mcp:Disabled"] = (!enabled).ToString() });
        using var client = host.CreateClient();

        using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), "/mcp"));

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Equal(["POST"], response.Content.Headers.Allow);
    }

    [Fact]
    public async Task Check1_TheHostCanTurnTheFeatureOff()
    {
        await using var host = await McpTestHost.StartAsync(new() { ["Mcp:Disabled"] = "true" });
        var token = await host.CreateTokenAsync();

        await AssertRefusedAsync(host, token.Token, HttpStatusCode.NotFound, "disabled");
    }

    [Theory]
    [InlineData("Production", "127.0.0.1", false)]
    [InlineData("Development", "192.0.2.1", false)]
    [InlineData("Development", "127.0.0.1", true)]
    public async Task Check2_PlainHttpIsOnlyForLocalDevelopment(string environment, string address, bool allowed)
    {
        await using var host = new McpTestHost(
            environment: environment,
            services: services => services.AddSingleton<IStartupFilter>(new RemoteAddress(IPAddress.Parse(address))));
        await host.EnableAsync();

        using var response = await PostAsync(host, UnknownToken, "http://localhost/mcp");

        // An allowed request gets as far as the check of the token
        Assert.Equal(allowed ? "unauthorized" : "https_required", await ReadCodeAsync(response));
        Assert.Equal(allowed ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("https://evil.example", false)]
    [InlineData("http://localhost", false)]
    [InlineData("null", false)]
    [InlineData("https://localhost", true)]
    [InlineData("https://LOCALHOST:443", true)]
    public async Task Check3_AForeignOriginIsRefused(string origin, bool allowed)
    {
        await using var host = await McpTestHost.StartAsync();

        using var response = await PostAsync(host, UnknownToken, change: x => x.Headers.Add("Origin", origin));

        Assert.Equal(allowed ? "unauthorized" : "origin_not_allowed", await ReadCodeAsync(response));
        Assert.Equal(allowed ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bbmcp_short")]
    [InlineData("other_aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task Check4_AWrongFormatIsRefusedWithoutTheDatabase(string? token)
    {
        // The database is not available: an answer of 401 proves that nobody asked it
        await using var host = HostWithoutDatabase();

        await AssertRefusedAsync(host, token, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task Check5_ADatabaseThatDoesNotAnswerGives503()
    {
        await using var host = HostWithoutDatabase();

        using var response = await PostAsync(host, UnknownToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("unavailable", await ReadCodeAsync(response));
        Assert.Equal(TimeSpan.FromSeconds(30), response.Headers.RetryAfter?.Delta);
    }

    [Theory]
    [InlineData("10.08.00")]
    [InlineData(null)]
    public async Task Check6_AnOlderDatabaseNeedsAnUpgrade(string? version)
    {
        await using var host = new McpTestHost();
        if (version is not null)
            await host.SetSettingAsync("VersionNumber", version);
        await host.SetSettingAsync("McpEnabled", "True");

        await AssertRefusedAsync(host, UnknownToken, HttpStatusCode.ServiceUnavailable, "upgrade_needed");
    }

    [Theory]
    [InlineData("False")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Check7_TheFeatureIsOffUntilAnAdministratorTurnsItOn(string? setting)
    {
        await using var host = new McpTestHost();
        await host.SetSettingAsync("VersionNumber", AppSchema.CurrentVersion);
        if (setting is not null)
            await host.SetSettingAsync("McpEnabled", setting);
        var token = await host.CreateTokenAsync(userId: await host.AddUserAsync("admin"));

        await AssertRefusedAsync(host, token.Token, HttpStatusCode.NotFound, "disabled");
    }

    [Fact]
    public async Task Check8_AnUnknownTokenIsRefusedAndNeverLogged()
    {
        await using var host = await McpTestHost.StartAsync();
        var token = await host.CreateTokenAsync();
        await host.WithAsync<McpTokenService, bool>(x => x.RevokeAsync(token.TokenId));

        using var unknown = await PostAsync(host, UnknownToken);
        using var revoked = await PostAsync(host, token.Token);

        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal("Bearer error=\"invalid_token\"", unknown.Headers.WwwAuthenticate.ToString());
        // The answer does not say which check failed, the log does
        Assert.Equal(await unknown.Content.ReadAsStringAsync(), await revoked.Content.ReadAsStringAsync());
        Assert.Contains($"{token.TokenId} was refused: revoked", host.Log.Text);
        Assert.DoesNotContain(token.Token, host.Log.Text);
        Assert.DoesNotContain(UnknownToken, host.Log.Text);
    }

    [Fact]
    public async Task Check9_TooManyRequestsOfOneTokenAreRefused()
    {
        await using var host = await McpTestHost.StartAsync(new() { ["Mcp:RequestsPerMinute"] = "3" });
        var first = await host.CreateTokenAsync();
        var second = await host.CreateTokenAsync();

        for (var i = 0; i < 3; i++)
        {
            using var allowed = await PostAsync(host, first.Token);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using var refused = await PostAsync(host, first.Token);
        using var other = await PostAsync(host, second.Token);
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        using var later = await PostAsync(host, first.Token);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("rate_limited", await ReadCodeAsync(refused));
        Assert.InRange(refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
    }

    [Fact]
    public async Task TheSignInCookie_DoesNotWorkOnTheEndpoint()
    {
        await using var host = await McpTestHost.StartAsync();

        var cookie = await TestSignIn.CreateCookieAsync(host, host.AdministratorId);
        using var response = await PostAsync(host, null, change: x => x.Headers.Add("Cookie", cookie));
        // The cookie is a good one: a controller for administrators accepts it
        using var client = host.CreateClient();
        using var themes = new HttpRequestMessage(HttpMethod.Get, "/api/themes");
        themes.Headers.Add("Cookie", cookie);
        using var themesResponse = await client.SendAsync(themes);

        Assert.Equal(HttpStatusCode.OK, themesResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task TheToken_DoesNotWorkOnTheWebsite()
    {
        await using var host = await McpTestHost.StartAsync();
        var token = await host.CreateTokenAsync();

        using var themes = await PostAsync(host, token.Token, "/api/themes/import");
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        using var list = await client.GetAsync("/api/themes");

        // The cookie scheme answers, with its redirect to the sign-in page or a 401
        Assert.Contains(themes.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Redirect });
        Assert.Contains(list.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Redirect });
    }

    [Fact]
    public async Task Startup_DoesNotWriteIntoTheProject()
    {
        await using var host = await McpTestHost.StartAsync();

        Assert.StartsWith(Path.GetTempPath(), host.Services.GetRequiredService<IWebHostEnvironment>().ContentRootPath);
        Assert.StartsWith(Path.GetTempPath(), host.Services.GetRequiredService<UserContentPaths>().PublicRoot);
    }

    private static McpTestHost HostWithoutDatabase() => new(services: services =>
    {
        // Port 1 refuses every connection at once
        McpTestHost.RemoveContext<BlazorBlogsContext>(services);
        services.AddDbContext<BlazorBlogsContext>(options => options.UseSqlServer(
            "Server=127.0.0.1,1;Database=none;Connect Timeout=1;Encrypt=False"));
    });

    private static async Task AssertRefusedAsync(McpTestHost host, string? token, HttpStatusCode status, string code)
    {
        using var response = await PostAsync(host, token);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, await ReadCodeAsync(response));
        Assert.Equal(status == HttpStatusCode.Unauthorized, response.Headers.WwwAuthenticate.Count > 0);
    }

    private static async Task<string?> ReadCodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    private static async Task<HttpResponseMessage> PostAsync(
        McpTestHost host,
        string? token,
        string address = "/mcp",
        Action<HttpRequestMessage>? change = null)
    {
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, address)
        {
            Content = new StringContent(
                """
                {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}
                """,
                Encoding.UTF8,
                "application/json")
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        if (token is not null)
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
        change?.Invoke(request);
        return await client.SendAsync(request);
    }

    private sealed class RemoteAddress(IPAddress address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, run) =>
            {
                context.Connection.RemoteIpAddress = address;
                return run(context);
            });
            next(app);
        };
    }
}
