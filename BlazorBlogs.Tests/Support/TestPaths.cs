using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;

namespace BlazorBlogs.Tests.Support;

internal static class TestPaths
{
    /// <summary>The paths of a site that keeps its files in the folder "content" below root.</summary>
    public static UserContentPaths Create(string root) => new(
        new Environment { ContentRootPath = root, WebRootPath = Path.Combine(root, "wwwroot") },
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:UserContentPath"] = Path.Combine(root, "content")
            })
            .Build());

    private sealed class Environment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "Tests";
        public string EnvironmentName { get; set; } = "Production";
        public string ContentRootPath { get; set; } = "";
        public string WebRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
