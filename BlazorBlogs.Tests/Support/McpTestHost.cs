using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using BlazorBlogs.Mcp;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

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
    private readonly Dictionary<string, string?> _configuration;
    private readonly Action<IServiceCollection>? _services;
    private readonly string _environment;

    public McpTestHost(
        Dictionary<string, string?>? configuration = null,
        Action<IServiceCollection>? services = null,
        string environment = "Production")
    {
        _configuration = configuration ?? [];
        _services = services;
        _environment = environment;
        Directory.CreateDirectory(Path.Combine(ContentRoot, "wwwroot"));
        ClientOptions.BaseAddress = new Uri("https://localhost");
        ClientOptions.AllowAutoRedirect = false;
    }

    public string ContentRoot => Path.Combine(_root, "site");
    public string UserContent => Path.Combine(_root, "content");
    public TestClock Clock { get; } = new();
    public TestLog Log { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environment);
        builder.UseContentRoot(ContentRoot);
        builder.UseWebRoot(Path.Combine(ContentRoot, "wwwroot"));
        builder.UseSetting("Storage:UserContentPath", UserContent);
        foreach (var (key, value) in _configuration)
            builder.UseSetting(key, value);
        builder.ConfigureLogging(logging => logging.AddProvider(Log));
        builder.ConfigureServices(services =>
        {
            UseMemory<BlazorBlogsContext>(services, "blogs");
            UseMemory<ApplicationDbContext>(services, "identity");
            services.Replace(ServiceDescriptor.Singleton<TimeProvider>(Clock));
            _services?.Invoke(services);
        });
    }

    private void UseMemory<TContext>(IServiceCollection services, string name)
        where TContext : DbContext
    {
        RemoveContext<TContext>(services);
        services.AddDbContext<TContext>(options =>
            options.UseInMemoryDatabase($"{_databaseName}-{name}")
                // A database in memory has no transactions
                .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
    }

    public static void RemoveContext<TContext>(IServiceCollection services)
        where TContext : DbContext
    {
        services.RemoveAll<DbContextOptions<TContext>>();
        services.RemoveAll<IDbContextOptionsConfiguration<TContext>>();
    }

    /// <summary>Starts a host with a current database, the feature turned on and one administrator.</summary>
    public static async Task<McpTestHost> StartAsync(
        Dictionary<string, string?>? configuration = null,
        Action<IServiceCollection>? services = null)
    {
        var host = new McpTestHost(configuration, services);
        await host.EnableAsync();
        host.AdministratorId = await host.AddUserAsync("admin");
        return host;
    }

    public string AdministratorId { get; private set; } = "";

    public async Task EnableAsync()
    {
        await SetSettingAsync("VersionNumber", AppSchema.CurrentVersion);
        await SetSettingAsync("McpEnabled", "True");
    }

    public Task SetSettingAsync(string name, string value) =>
        WithAsync<GeneralSettingsService>(x => x.SetSettingAsync(name, value));

    public Task<string> GetSettingAsync(string name) =>
        WithAsync<GeneralSettingsService, string>(x => x.GetSettingAsync(name));

    public async Task WithAsync<T>(Func<T, Task> action) where T : notnull
    {
        await using var scope = Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<T>());
    }

    public async Task<TResult> WithAsync<T, TResult>(Func<T, Task<TResult>> action) where T : notnull
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<T>());
    }

    public Task<T> DbAsync<T>(Func<BlazorBlogsContext, Task<T>> action) => WithAsync(action);

    /// <summary>Adds rows to the blog database.</summary>
    public Task AddAsync(params object[] rows) => WithAsync<BlazorBlogsContext>(async context =>
    {
        context.AddRange(rows);
        await context.SaveChangesAsync();
    });

    public Task<string> AddUserAsync(string name, bool administrator = true, bool confirmed = true) =>
        WithAsync<IServiceProvider, string>(async services =>
        {
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
            const string role = UserAdministrationService.AdministratorsRole;
            if (!await roles.RoleExistsAsync(role))
                Assert.True((await roles.CreateAsync(new IdentityRole(role))).Succeeded);

            var user = new ApplicationUser
            {
                UserName = name,
                Email = $"{name}@example.com",
                DisplayName = name,
                EmailConfirmed = confirmed
            };
            Assert.True((await users.CreateAsync(user)).Succeeded);
            if (administrator)
                Assert.True((await users.AddToRoleAsync(user, role)).Succeeded);

            // The two contexts share one database in production, but not in memory
            var context = services.GetRequiredService<BlazorBlogsContext>();
            context.AspNetUsers.Add(new AspNetUsers
            {
                Id = user.Id,
                UserName = name,
                Email = user.Email,
                DisplayName = name,
                EmailConfirmed = confirmed
            });
            await context.SaveChangesAsync();
            return user.Id;
        });

    public Task ChangeUserAsync(string userId, Func<UserManager<ApplicationUser>, ApplicationUser, Task> change) =>
        WithAsync<UserManager<ApplicationUser>>(async users => await change(users, (await users.FindByIdAsync(userId))!));

    public Task<McpTokenCreated> CreateTokenAsync(
        McpAccess access = McpAccess.Full,
        string? userId = null,
        int days = 90,
        string name = "Test") =>
        WithAsync<McpTokenService, McpTokenCreated>(x => x.CreateAsync(userId ?? AdministratorId, name, access, days));

    /// <summary>Connects the client of the SDK, with a new token if none is given.</summary>
    public async Task<TestAssistant> ConnectAsync(
        McpAccess access = McpAccess.Full,
        string? userId = null,
        McpTokenCreated? token = null)
    {
        token ??= await CreateTokenAsync(access, userId);
        var http = CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri("https://localhost/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp
            },
            http,
            ownsHttpClient: true);
        return new TestAssistant(await McpClient.CreateAsync(transport), token);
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

/// <summary>A clock that a test can move forward.</summary>
internal sealed class TestClock : TimeProvider
{
    private TimeSpan _offset;

    /// <summary>Lets each wait end at once, and moves the clock forward by its length.</summary>
    public bool SkipWaiting { get; set; }

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + _offset;

    public override long GetTimestamp() =>
        base.GetTimestamp() + (long)(_offset.TotalSeconds * TimestampFrequency);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (!SkipWaiting || dueTime <= TimeSpan.Zero || period != Timeout.InfiniteTimeSpan)
            return base.CreateTimer(callback, state, dueTime, period);
        Advance(dueTime);
        return base.CreateTimer(callback, state, TimeSpan.Zero, period);
    }

    public void Advance(TimeSpan by) => _offset += by;
}

/// <summary>Keeps what the application logs.</summary>
internal sealed class TestLog : ILoggerProvider, ILogger
{
    private readonly List<string> _lines = [];

    public string Text
    {
        get
        {
            lock (_lines)
                return string.Join("\n", _lines);
        }
    }

    public ILogger CreateLogger(string categoryName) => this;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        lock (_lines)
            _lines.Add($"{logLevel}: {formatter(state, exception)} {exception}");
    }

    public void Dispose()
    {
    }
}

internal sealed record ToolReply(bool IsError, string Text)
{
    public JsonElement Json { get; } = JsonDocument.Parse(Text).RootElement;
    public string? Code => IsError ? Json.GetProperty("code").GetString() : null;
    public string? Message => IsError ? Json.GetProperty("message").GetString() : null;
}

internal sealed class TestAssistant(McpClient client, McpTokenCreated token) : IAsyncDisposable
{
    public McpClient Client => client;
    public Guid TokenId => token.TokenId;

    public async Task<IReadOnlyList<string>> ListToolNamesAsync() =>
        (await client.ListToolsAsync()).Select(x => x.Name).ToList();

    public async Task<ToolReply> CallAsync(string tool, object? arguments = null, CancellationToken ct = default)
    {
        var values = arguments is null
            ? []
            : JsonSerializer.SerializeToElement(arguments).EnumerateObject()
                .ToDictionary(x => x.Name, x => (object?)x.Value.Clone());
        var result = await client.CallToolAsync(tool, values, cancellationToken: ct);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content));
        Assert.Null(result.StructuredContent);
        var reply = new ToolReply(result.IsError == true, text.Text);
        CheckNames(tool, reply.Json);
        return reply;
    }

    // No tool returns a secret. These four only say whether one is set.
    private static readonly string[] StateNames =
        ["smtpPasswordState", "googleClientSecretState", "stripeSecretKeyState", "stripeWebhookSecretState"];

    private static void CheckNames(string tool, JsonElement json)
    {
        if (json.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in json.EnumerateArray())
                CheckNames(tool, item);
        }
        else if (json.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in json.EnumerateObject())
            {
                if (StateNames.Contains(property.Name))
                    Assert.Contains(property.Value.GetString(), new[] { "set", "not set" });
                else
                    Assert.False(
                        Regex.IsMatch(property.Name, "password|secret|apikey|token", RegexOptions.IgnoreCase),
                        $"{tool} returns {property.Name}.");
                CheckNames(tool, property.Value);
            }
        }
    }

    /// <summary>Calls a tool that must succeed.</summary>
    public async Task<JsonElement> GetAsync(string tool, object? arguments = null)
    {
        var reply = await CallAsync(tool, arguments);
        Assert.False(reply.IsError, reply.Text);
        return reply.Json;
    }

    public ValueTask DisposeAsync() => client.DisposeAsync();
}
