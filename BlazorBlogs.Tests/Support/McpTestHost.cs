using BlazorBlogs.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BlazorBlogs.Tests.Support;

/// <summary>
/// Starts the real application with databases in memory. It runs in a temporary content
/// root, because startup moves the connection string out of the appsettings.json it finds
/// there, and it must never find the one of this repository.
/// </summary>
internal class McpTestHost : WebApplicationFactory<Program>
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "blazorblogs-tests", Guid.NewGuid().ToString("N"));
    private readonly string _databaseName = Guid.NewGuid().ToString("N");

    public McpTestHost()
    {
        Directory.CreateDirectory(Path.Combine(ContentRoot, "wwwroot"));
        ClientOptions.BaseAddress = new Uri("https://localhost");
        ClientOptions.AllowAutoRedirect = false;
    }

    public string ContentRoot => Path.Combine(_root, "site");
    public string UserContent => Path.Combine(_root, "content");

    protected virtual string EnvironmentName => "Production";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(EnvironmentName);
        builder.UseContentRoot(ContentRoot);
        builder.UseWebRoot(Path.Combine(ContentRoot, "wwwroot"));
        builder.UseSetting("Storage:UserContentPath", UserContent);
        builder.ConfigureServices(services =>
        {
            UseMemory<BlazorBlogsContext>(services, "blogs");
            UseMemory<ApplicationDbContext>(services, "identity");
            ConfigureTestServices(services);
        });
    }

    protected virtual void ConfigureTestServices(IServiceCollection services)
    {
    }

    private void UseMemory<TContext>(IServiceCollection services, string name)
        where TContext : DbContext
    {
        services.RemoveAll<DbContextOptions<TContext>>();
        services.RemoveAll<IDbContextOptionsConfiguration<TContext>>();
        services.AddDbContext<TContext>(options =>
            options.UseInMemoryDatabase($"{_databaseName}-{name}"));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
            return;
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }
        catch (IOException)
        {
            // A file that is still open stays in the temporary folder.
        }
    }
}
