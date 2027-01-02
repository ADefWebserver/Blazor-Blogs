using System.Net;
using BlazorBlogs.Data;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace BlazorBlogs.Tests.Support;

/// <summary>The browser of a signed-in person, with the antiforgery token that a page would give it.</summary>
internal sealed class TestBrowser : IDisposable
{
    private readonly HttpClient _client;
    private readonly string _formToken;

    private TestBrowser(HttpClient client, string formToken)
    {
        _client = client;
        _formToken = formToken;
    }

    public static Task<TestBrowser> SignInAsync(McpTestHost host, string? userId = null) =>
        host.WithAsync<IServiceProvider, TestBrowser>(async services =>
        {
            userId ??= host.AdministratorId;
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            var factory = services.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>();
            var antiforgery = services.GetRequiredService<IAntiforgery>();

            var page = new DefaultHttpContext
            {
                RequestServices = services,
                User = await factory.CreateAsync((await users.FindByIdAsync(userId))!)
            };
            page.Request.Scheme = "https";
            var tokens = antiforgery.GetAndStoreTokens(page);
            var cookie = page.Response.Headers.SetCookie.ToString().Split(';')[0];

            var client = host.CreateClient();
            client.DefaultRequestHeaders.Add("Cookie", $"{await TestSignIn.CreateCookieAsync(host, userId)}; {cookie}");
            return new TestBrowser(client, tokens.RequestToken!);
        });

    /// <summary>Posts a form, by default with the antiforgery token.</summary>
    public async Task<HttpResponseMessage> PostAsync(
        string path,
        bool withToken = true,
        (string Name, byte[] Content)? file = null)
    {
        var form = new MultipartFormDataContent();
        if (withToken)
            form.Add(new StringContent(_formToken), "__RequestVerificationToken");
        if (file is var (name, content) && name is not null)
            form.Add(new ByteArrayContent(content), "file", name);
        return await _client.PostAsync(path, form);
    }

    /// <summary>Approves a request. The answer must lead back to its page.</summary>
    public async Task ApproveAsync(Guid requestId) => await DecideAsync(requestId, "approve");

    public async Task RejectAsync(Guid requestId) => await DecideAsync(requestId, "reject");

    private async Task DecideAsync(Guid requestId, string decision)
    {
        using var response = await PostAsync($"/api/assistants/requests/{requestId}/{decision}");
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal($"/assistants/requests/{requestId}", response.Headers.Location!.OriginalString);
    }

    public void Dispose() => _client.Dispose();
}
