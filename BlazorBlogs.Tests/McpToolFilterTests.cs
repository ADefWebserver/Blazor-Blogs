using System.ComponentModel;
using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using BlazorBlogs.Mcp;
using BlazorBlogs.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;

namespace BlazorBlogs.Tests;

public sealed class McpToolFilterTests
{
    [Fact]
    public async Task ReadOnlyToken_SeesAndCallsOnlyReadTools()
    {
        await using var host = await StartAsync();
        await using var reader = await host.ConnectAsync(McpAccess.ReadOnly);
        await using var writer = await host.ConnectAsync();

        var readerNames = await reader.ListToolNamesAsync();
        var writerNames = await writer.ListToolNamesAsync();
        var read = await reader.CallAsync("get_sample");
        var write = await reader.CallAsync("create_sample", new { text = "x" });
        var ask = await reader.CallAsync("request_sample");

        Assert.Contains("get_sample", readerNames);
        Assert.DoesNotContain("create_sample", readerNames);
        Assert.DoesNotContain("request_sample", readerNames);
        Assert.Contains("create_sample", writerNames);
        Assert.Contains("request_sample", writerNames);
        Assert.False(read.IsError);
        Assert.Equal("forbidden", write.Code);
        Assert.Equal("forbidden", ask.Code);
        Assert.Equal(0, Sample(host).Created);
        Assert.Empty(await AuditAsync(host));
    }

    [Fact]
    public async Task ACallToAnUnknownTool_IsAnErrorOfTheProtocol()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();

        var error = await Assert.ThrowsAnyAsync<Exception>(() => assistant.CallAsync("delete_everything"));

        Assert.Contains("delete_everything", error.Message);
    }

    [Fact]
    public async Task WriteLimit_CountsWriteAndAskToolsForEachToken()
    {
        await using var host = await StartAsync(new() { ["Mcp:WritesPerMinute"] = "2" });
        await using var assistant = await host.ConnectAsync();
        await using var other = await host.ConnectAsync();

        await assistant.GetAsync("create_sample", new { text = "1" });
        await assistant.GetAsync("request_sample");
        var refused = await assistant.CallAsync("create_sample", new { text = "2" });
        var read = await assistant.CallAsync("get_sample");
        var otherToken = await other.CallAsync("create_sample", new { text = "3" });
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        var later = await assistant.CallAsync("create_sample", new { text = "4" });

        Assert.Equal("rate_limited", refused.Code);
        Assert.InRange(refused.Json.GetProperty("details").GetProperty("retryAfterSeconds").GetInt32(), 1, 60);
        Assert.False(read.IsError);
        Assert.False(otherToken.IsError);
        Assert.False(later.IsError);
        Assert.Equal(3, Sample(host).Created);
    }

    [Fact]
    public async Task ARepeatedCreate_ReturnsTheFirstResult()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();
        await using var other = await host.ConnectAsync();

        var first = await assistant.GetAsync("create_sample", new { text = "a", count = 2 });
        var repeated = await assistant.GetAsync("create_sample", new { count = 2, text = "a" });
        var different = await assistant.GetAsync("create_sample", new { text = "b", count = 2 });
        var otherToken = await other.GetAsync("create_sample", new { text = "a", count = 2 });
        host.Clock.Advance(TimeSpan.FromMinutes(10));
        var later = await assistant.GetAsync("create_sample", new { text = "a", count = 2 });

        Assert.Equal(1, first.GetProperty("id").GetInt32());
        Assert.False(first.TryGetProperty("repeated", out _));
        Assert.Equal(1, repeated.GetProperty("id").GetInt32());
        Assert.True(repeated.GetProperty("repeated").GetBoolean());
        Assert.Equal(2, different.GetProperty("id").GetInt32());
        Assert.Equal(3, otherToken.GetProperty("id").GetInt32());
        Assert.Equal(4, later.GetProperty("id").GetInt32());
        Assert.Equal(4, (await AuditAsync(host)).Count);
    }

    [Fact]
    public async Task TwoEqualCreatesAtTheSameTime_RunOnce()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();
        var sample = Sample(host);
        sample.Gate = new TaskCompletionSource();

        var first = assistant.GetAsync("create_sample", new { text = "a" });
        await sample.Entered.WaitAsync(TimeSpan.FromSeconds(20));
        var second = assistant.GetAsync("create_sample", new { text = "a" });
        await Task.Delay(200);
        Assert.False(second.IsCompleted);
        sample.Gate.SetResult();
        var results = await Task.WhenAll(first, second);

        Assert.Equal(1, sample.Created);
        Assert.All(results, x => Assert.Equal(1, x.GetProperty("id").GetInt32()));
        Assert.Single(results, x => x.TryGetProperty("repeated", out _));
    }

    [Fact]
    public async Task AFailedCreate_CanBeTriedAgain()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();
        Sample(host).Failure = new TimeoutException();

        var failed = await assistant.CallAsync("create_sample", new { text = "a" });
        Sample(host).Failure = null;
        var again = await assistant.CallAsync("create_sample", new { text = "a" });

        Assert.Equal("unavailable", failed.Code);
        Assert.False(again.IsError, again.Text);
        Assert.Equal(1, Sample(host).Created);
    }

    [Fact]
    public async Task Exceptions_BecomeCodesWithoutInternalDetails()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();
        async Task<ToolReply> FailAsync(Exception exception)
        {
            Sample(host).Failure = exception;
            return await assistant.CallAsync("get_sample");
        }

        var own = await FailAsync(new McpToolException("stale", "Read it again.", new { currentVersion = "abc" }));
        var unknown = await FailAsync(new InvalidOperationException("The server name is db-7."));

        Assert.Equal("stale", own.Code);
        Assert.Equal("Read it again.", own.Message);
        Assert.Equal("abc", own.Json.GetProperty("details").GetProperty("currentVersion").GetString());
        Assert.Equal("internal_error", unknown.Code);
        Assert.DoesNotContain("db-7", unknown.Text);
        Assert.Contains("db-7", host.Log.Text);
        Assert.Equal("not_found", (await FailAsync(new KeyNotFoundException("No post 7."))).Code);
        Assert.Equal("validation_failed", (await FailAsync(new ThemePackageValidationException("Bad."))).Code);
        Assert.Equal("conflict", (await FailAsync(new ThemePackageConflictException("Active."))).Code);
        Assert.Equal("unavailable", (await FailAsync(new IOException("C:\\secret\\path"))).Code);
        Assert.Equal("unavailable", (await FailAsync(new DbUpdateException("x"))).Code);
    }

    [Theory]
    [InlineData("""{ }""", "text")]
    [InlineData("""{ "text": "a", "count": "many" }""", "")]
    [InlineData("""{ "text": "a", "txet": "b" }""", "txet")]
    public async Task WrongArguments_AreAValidationError(string arguments, string expected)
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();

        var reply = await assistant.CallAsync("create_sample", System.Text.Json.JsonDocument.Parse(arguments).RootElement);

        Assert.Equal("validation_failed", reply.Code);
        Assert.Contains(expected, reply.Text);
        Assert.Equal(0, Sample(host).Created);
    }

    [Fact]
    public async Task ATooLongResult_IsAnError()
    {
        await using var host = await StartAsync(new() { ["Mcp:MaxResultChars"] = "1000" });
        await using var assistant = await host.ConnectAsync();
        Sample(host).Text = new string('<', 950);
        var fits = await assistant.CallAsync("get_sample");
        Sample(host).Text = new string('<', 1001);

        var tooLong = await assistant.CallAsync("get_sample");

        // The default encoder would make six characters of every "<"
        Assert.False(fits.IsError, fits.Text);
        Assert.Equal("result_too_large", tooLong.Code);
    }

    [Fact]
    public async Task Audit_RecordsWhoWhatAndTheOutcome()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();

        await assistant.GetAsync("create_sample", new { text = "a" });
        Sample(host).Failure = new McpToolException("conflict", "No.");
        await assistant.CallAsync("create_sample", new { text = "b" });
        await assistant.CallAsync("request_sample");
        await assistant.CallAsync("get_sample");
        Sample(host).Failure = null;
        await assistant.CallAsync("list_sample_people");

        var rows = await AuditAsync(host);
        Assert.Equal(
            ["create_sample Ok", "create_sample conflict", "request_sample Ok", "list_sample_people Ok"],
            rows.Select(x => $"{x.Tool} {x.Outcome}"));
        Assert.All(rows, x => Assert.Equal(assistant.TokenId, x.TokenId));
        Assert.All(rows, x => Assert.Equal("admin", x.UserName));
        Assert.Equal("Created sample 1", rows[0].Summary);
        Assert.Equal("1", rows[0].TargetId);

        // Only the change that worked is in the log of the website
        var log = Assert.Single(await host.DbAsync(x => x.Logs.ToListAsync()));
        Assert.Equal("Assistant \"Test\", create_sample: Created sample 1", log.LogAction);
        Assert.Equal("admin", log.LogUserName);
    }

    [Fact]
    public async Task AnOverwrite_SavesTheOldContentFirstAndKeepsOneRow()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();

        await assistant.GetAsync("update_sample", new { text = "new" });

        var row = Assert.Single(await AuditAsync(host));
        Assert.Equal("Ok", row.Outcome);
        Assert.Equal("""{"text":"old"}""", row.BeforeJson);
        Assert.Equal("new", Sample(host).Text);
    }

    [Fact]
    public async Task IfTheOldContentCannotBeSaved_NothingIsChanged()
    {
        var failing = new FailingAudit();
        await using var host = await StartAsync(audit: failing);
        await using var assistant = await host.ConnectAsync();
        failing.FailInserts = true;

        var reply = await assistant.CallAsync("update_sample", new { text = "new" });

        Assert.Equal("unavailable", reply.Code);
        Assert.Contains("nothing was changed", reply.Message);
        Assert.Equal("old", Sample(host).Text);
    }

    [Fact]
    public async Task IfTheOutcomeCannotBeSaved_TheResultStaysTheSame()
    {
        var failing = new FailingAudit();
        await using var host = await StartAsync(audit: failing);
        await using var assistant = await host.ConnectAsync();
        failing.FailUpdates = true;

        var reply = await assistant.CallAsync("update_sample", new { text = "new" });

        Assert.False(reply.IsError, reply.Text);
        Assert.Equal("new", Sample(host).Text);
        // The page shows this as "result unknown"
        Assert.Equal("Started", Assert.Single(await AuditAsync(host)).Outcome);
        Assert.Contains("could not be recorded", host.Log.Text);
    }

    [Fact]
    public async Task OldRows_AreRemovedAtMostOnceAnHour()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();
        var now = DateTime.UtcNow;
        static McpRequest Request(string action, DateTime expires, DateTime? finished) => new()
        {
            RequestId = Guid.NewGuid(),
            Action = action,
            Status = finished is null ? McpStatus.Waiting : McpStatus.Done,
            ExpiresUtc = expires,
            FinishedUtc = finished
        };
        await host.AddAsync(
            new McpAuditEntry { Tool = "old", CreatedUtc = now.AddDays(-181) },
            new McpAuditEntry { Tool = "recent", CreatedUtc = now.AddDays(-179) },
            Request("finished long ago", now.AddDays(-32), now.AddDays(-31)),
            Request("expired long ago", now.AddDays(-31), null),
            Request("finished", now.AddDays(-30), now.AddDays(-29)),
            new McpUpload { UploadId = Guid.NewGuid(), Kind = "old", ExpiresUtc = now.AddDays(-31) },
            new McpUpload { UploadId = Guid.NewGuid(), Kind = "recent", ExpiresUtc = now.AddDays(-29) });

        await assistant.GetAsync("create_sample", new { text = "a" });

        Assert.Equal(["recent", "create_sample"], (await AuditAsync(host)).Select(x => x.Tool));
        Assert.Equal(["finished"], await host.DbAsync(x => x.McpRequests.Select(r => r.Action).ToListAsync()));
        Assert.Equal(["recent"], await host.DbAsync(x => x.McpUploads.Select(r => r.Kind).ToListAsync()));

        await host.AddAsync(new McpAuditEntry { Tool = "old", CreatedUtc = now.AddDays(-181) });
        await assistant.GetAsync("create_sample", new { text = "b" });
        Assert.Contains(await AuditAsync(host), x => x.Tool == "old");

        host.Clock.Advance(TimeSpan.FromHours(1));
        await assistant.GetAsync("create_sample", new { text = "c" });
        Assert.DoesNotContain(await AuditAsync(host), x => x.Tool == "old");
    }

    [Fact]
    public async Task RecordLocks_RunOneAfterTheOtherForTheSameRecord()
    {
        var locks = new RecordLocks();
        var running = 0;
        var most = 0;
        async Task<bool> WorkAsync()
        {
            most = Math.Max(most, Interlocked.Increment(ref running));
            await Task.Delay(5);
            Interlocked.Decrement(ref running);
            return true;
        }

        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => locks.RunAsync("post:1", WorkAsync, default)));
        Assert.Equal(1, most);

        // Another record does not wait
        var gate = new TaskCompletionSource<bool>();
        var waiting = locks.RunAsync("post:1", () => gate.Task, default);
        Assert.True(await locks.RunAsync("post:2", WorkAsync, default).WaitAsync(TimeSpan.FromSeconds(10)));
        gate.SetResult(true);
        Assert.True(await waiting);
    }

    private static Task<McpTestHost> StartAsync(
        Dictionary<string, string?>? configuration = null,
        FailingAudit? audit = null) =>
        McpTestHost.StartAsync(configuration, services =>
        {
            services.AddSingleton<SampleState>();
            services.AddMcpServer().WithTools<SampleTools>(McpJson.Options);
            if (audit is not null)
                services.ConfigureDbContext<Data.BlazorBlogsContext>(options => options.AddInterceptors(audit));
        });

    private static SampleState Sample(McpTestHost host) => host.Services.GetRequiredService<SampleState>();

    private static Task<List<McpAuditEntry>> AuditAsync(McpTestHost host) =>
        host.DbAsync(x => x.McpAuditLog.AsNoTracking().OrderBy(a => a.AuditId).ToListAsync());

    private sealed class FailingAudit : SaveChangesInterceptor
    {
        public bool FailInserts { get; set; }
        public bool FailUpdates { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var states = eventData.Context!.ChangeTracker.Entries<McpAuditEntry>().Select(x => x.State).ToList();
            if (FailInserts && states.Contains(EntityState.Added) || FailUpdates && states.Contains(EntityState.Modified))
                throw new DbUpdateException("Simulated failure.");
            return ValueTask.FromResult(result);
        }
    }

    private sealed class SampleState
    {
        private readonly TaskCompletionSource _entered = new();

        public int Created;
        public string Text { get; set; } = "old";
        public Exception? Failure { get; set; }
        public TaskCompletionSource? Gate { get; set; }
        public Task Entered => _entered.Task;
        public void Enter() => _entered.TrySetResult();
    }

    [McpServerToolType]
    private sealed class SampleTools(
        SampleState state,
        McpAuditDetails details,
        McpAuditService audit,
        McpCallerAccessor callers)
    {
        [McpServerTool(Name = "get_sample", Title = "Get", ReadOnly = true), McpToolInfo(McpToolKind.Read), Description("Reads.")]
        public object Get() => state.Failure is null ? new { state.Text } : throw state.Failure;

        [McpServerTool(Name = "list_sample_people", Title = "List", ReadOnly = true)]
        [McpToolInfo(McpToolKind.Read, PersonalData = true), Description("Reads people.")]
        public object List() => new { };

        [McpServerTool(Name = "create_sample", Title = "Create", ReadOnly = false, Destructive = false)]
        [McpToolInfo(McpToolKind.Write), Description("Creates.")]
        public async Task<object> Create(string text, int count = 1)
        {
            state.Enter();
            if (state.Gate is not null)
                await state.Gate.Task;
            if (state.Failure is not null)
                throw state.Failure;
            var id = Interlocked.Increment(ref state.Created);
            details.TargetId = id.ToString();
            details.Summary = $"Created sample {id}";
            return new { id, text, count };
        }

        [McpServerTool(Name = "update_sample", Title = "Update", ReadOnly = false, Destructive = true)]
        [McpToolInfo(McpToolKind.Write), Description("Updates.")]
        public async Task<object> Update(string text, CancellationToken ct)
        {
            details.Before = new { state.Text };
            await audit.SaveBeforeAsync(McpAuditSubject.From(await callers.GetAsync()), "update_sample", details, ct);
            state.Text = text;
            return new { text };
        }

        [McpServerTool(Name = "request_sample", Title = "Ask", ReadOnly = false, Destructive = false)]
        [McpToolInfo(McpToolKind.Ask), Description("Asks.")]
        public object Ask() => new { };
    }
}
