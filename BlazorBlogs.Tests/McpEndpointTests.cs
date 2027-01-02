using System.Net;
using BlazorBlogs.Tests.Support;

namespace BlazorBlogs.Tests;

public sealed class McpEndpointTests
{
    [Fact]
    public async Task HomePage_RedirectsToTheInstallWizardWithoutADatabase()
    {
        await using var host = new McpTestHost();
        using var client = host.CreateClient();

        using var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.EndsWith("installwizard/INSTALL", response.Headers.Location!.ToString());
    }
}
