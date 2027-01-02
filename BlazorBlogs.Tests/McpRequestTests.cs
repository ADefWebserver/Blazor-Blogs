using System.Net;
using System.Text.Json;
using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using BlazorBlogs.Mcp;
using BlazorBlogs.Mcp.Requests;
using BlazorBlogs.Tests.Support;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlazorBlogs.Tests;

public sealed class McpRequestTests
{
    [Fact]
    public async Task AnApprovedRequest_RunsAndIsRecorded()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();
        using var browser = await TestBrowser.SignInAsync(host);

        var asked = await assistant.GetAsync("request_delete_post", new { postId = 42, reason = "Duplicate of post 40" });
        var id = asked.GetProperty("requestId").GetGuid();
        var waiting = await assistant.GetAsync("get_request", new { requestId = id });
        var countBefore = await host.DbAsync(x => x.Blogs.CountAsync());
        await browser.ApproveAsync(id);
        var done = await assistant.GetAsync("get_request", new { requestId = id });
        var audit = await host.DbAsync(x => x.McpAuditLog.SingleAsync(y => y.Tool == "delete_post"));

        Assert.Equal("Waiting", asked.GetProperty("status").GetString());
        Assert.Equal("Delete post 42 \"Garden news\"", asked.GetProperty("summary").GetString());
        Assert.Equal($"https://localhost/assistants/requests/{id}", asked.GetProperty("approvalUrl").GetString());
        Assert.Contains("Nothing has changed yet", asked.GetProperty("next").GetString());
        Assert.Equal("Duplicate of post 40", waiting.GetProperty("reason").GetString());
        Assert.Contains("<p>Content</p>", waiting.GetProperty("untrusted").GetRawText());
        Assert.Equal(1, countBefore);
        Assert.Equal("Done", done.GetProperty("status").GetString());
        Assert.Equal(42, done.GetProperty("result").GetProperty("deletedPostId").GetInt32());
        Assert.Equal(0, await host.DbAsync(x => x.Blogs.CountAsync()));
        Assert.Equal("Ok", audit.Outcome);
        Assert.Equal(id, audit.ReferenceId);
        Assert.Equal(assistant.TokenId, audit.TokenId);
        Assert.Equal("Delete post 42. Approved by admin.", audit.Summary);
        Assert.Contains("<p>Content</p>", audit.BeforeJson);
        Assert.Contains(await host.DbAsync(x => x.Logs.ToListAsync()), x => x.LogAction.Contains("delete_post"));
    }

    [Fact]
    public async Task ARejectedRequest_ChangesNothingAndCannotBeApprovedLater()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();
        using var browser = await TestBrowser.SignInAsync(host);
        var id = await AskAsync(assistant);

        await browser.RejectAsync(id);
        await browser.ApproveAsync(id);

        var request = await GetAsync(host, id);
        Assert.Equal("Rejected", request.Status);
        Assert.Equal("admin", request.DecidedBy);
        Assert.Equal(1, await host.DbAsync(x => x.Blogs.CountAsync()));
    }

    [Fact]
    public async Task AChangedPost_MakesTheRequestStale()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();
        using var browser = await TestBrowser.SignInAsync(host);
        var id = await AskAsync(assistant);

        await ChangeTitleAsync(host, "New title");
        await browser.ApproveAsync(id);

        var request = await GetAsync(host, id);
        Assert.Equal("Stale", request.Status);
        Assert.NotNull(request.FinishedUtc);
        Assert.Equal(1, await host.DbAsync(x => x.Blogs.CountAsync()));
        Assert.Equal("stale", (await host.DbAsync(x => x.McpAuditLog.SingleAsync(y => y.ReferenceId == id))).Outcome);
    }

    [Fact]
    public async Task AnActionThatFindsAChange_MakesTheRequestStale()
    {
        await using var host = await StartAsync(new TestAction { Error = new McpToolException(McpErrors.Stale, "Changed") });
        using var browser = await TestBrowser.SignInAsync(host);
        var id = await AskForTestAsync(host);

        await browser.ApproveAsync(id);

        var request = await GetAsync(host, id);
        Assert.Equal("Stale", request.Status);
        Assert.Equal("Changed", request.Error);
    }

    [Fact]
    public async Task ADeletedPost_MakesTheRequestStale()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();
        using var browser = await TestBrowser.SignInAsync(host);
        var id = await AskAsync(assistant);
        await host.WithAsync<ContentAdministrationService>(x => x.DeletePostAsync(42, _ => Task.CompletedTask, default));

        await browser.ApproveAsync(id);

        var request = await GetAsync(host, id);
        Assert.Equal("Stale", request.Status);
        Assert.Contains("no post 42", request.Error);
    }

    [Fact]
    public async Task TwoApprovalsAtTheSameTime_RunTheActionOnce()
    {
        var action = new TestAction { Gate = new TaskCompletionSource() };
        await using var host = await StartAsync(action);
        var second = await host.AddUserAsync("second");
        using var firstBrowser = await TestBrowser.SignInAsync(host);
        using var secondBrowser = await TestBrowser.SignInAsync(host, second);
        var id = await AskForTestAsync(host);

        var first = firstBrowser.ApproveAsync(id);
        await action.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await secondBrowser.ApproveAsync(id);
        var during = await GetAsync(host, id);
        action.Gate.SetResult();
        await first;

        Assert.Equal("Running", during.Status);
        Assert.Equal("admin", during.DecidedBy);
        Assert.Equal(1, action.Runs);
        Assert.Equal("Done", (await GetAsync(host, id)).Status);
    }

    [Fact]
    public async Task ABrowserThatIsClosed_DoesNotStopTheAction()
    {
        var action = new TestAction { Gate = new TaskCompletionSource() };
        await using var host = await StartAsync(action);
        var id = await AskForTestAsync(host);
        using var closed = new CancellationTokenSource();

        var approving = host.WithAsync<McpRequestService, McpRequestInfo>(
            x => x.ApproveAsync(id, host.AdministratorId, "https://localhost/", closed.Token));
        await action.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        closed.Cancel();
        action.Gate.SetResult();

        Assert.Equal("Done", (await approving).Status);
        Assert.False(action.SawCancellation);
    }

    [Fact]
    public async Task AFailedAction_ShowsTheErrorAndIsNotTriedAgain()
    {
        var action = new TestAction { Error = new McpToolException("conflict", "The theme is active.") };
        await using var host = await StartAsync(action);
        await using var assistant = await host.ConnectAsync();
        using var browser = await TestBrowser.SignInAsync(host);
        var id = await AskForTestAsync(host);

        await browser.ApproveAsync(id);
        await browser.ApproveAsync(id);
        var request = await assistant.GetAsync("get_request", new { requestId = id });

        Assert.Equal("Failed", request.GetProperty("status").GetString());
        Assert.Equal("The theme is active.", request.GetProperty("error").GetString());
        Assert.Equal(1, action.Runs);
        Assert.Equal("conflict", (await host.DbAsync(x => x.McpAuditLog.SingleAsync(y => y.ReferenceId == id))).Outcome);
    }

    [Fact]
    public async Task AnUnexpectedError_IsOnlyInTheServerLog()
    {
        var action = new TestAction { Error = new InvalidOperationException("Connection string: x") };
        await using var host = await StartAsync(action);
        using var browser = await TestBrowser.SignInAsync(host);
        var id = await AskForTestAsync(host);

        await browser.ApproveAsync(id);

        Assert.DoesNotContain("Connection", (await GetAsync(host, id)).Error);
        Assert.Contains("Connection string: x", host.Log.Text);
    }

    [Fact]
    public async Task ARequest_ExpiresAfter24Hours()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();
        var id = await AskAsync(assistant);

        host.Clock.Advance(TimeSpan.FromHours(24) + TimeSpan.FromSeconds(1));
        using var browser = await TestBrowser.SignInAsync(host);
        await browser.ApproveAsync(id);
        var expired = await assistant.GetAsync("list_requests", new { status = "expired" });
        var waiting = await assistant.GetAsync("list_requests", new { status = "Waiting" });

        Assert.Equal("Expired", (await GetAsync(host, id)).Status);
        Assert.Equal(1, expired.GetProperty("total").GetInt32());
        Assert.Equal(0, waiting.GetProperty("total").GetInt32());
        Assert.Equal(1, await host.DbAsync(x => x.Blogs.CountAsync()));
    }

    [Fact]
    public async Task AnActionThatNeverEnded_IsShownAsInterrupted()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();
        using var browser = await TestBrowser.SignInAsync(host);
        var id = await AskAsync(assistant);
        await host.WithAsync<BlazorBlogsContext>(async x =>
        {
            var row = await x.McpRequests.SingleAsync();
            row.Status = McpStatus.Running;
            row.DecidedUtc = host.Clock.GetUtcNow().UtcDateTime;
            await x.SaveChangesAsync();
        });

        var early = await GetAsync(host, id);
        host.Clock.Advance(TimeSpan.FromMinutes(11));
        var late = await GetAsync(host, id);
        await browser.ApproveAsync(id);

        Assert.False(early.Interrupted);
        Assert.True(late.Interrupted);
        Assert.Equal(1, await host.DbAsync(x => x.Blogs.CountAsync()));
    }

    [Fact]
    public async Task TheSameRequest_IsNotStoredTwice()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();
        var first = await AskAsync(assistant, "One reason");

        var second = await AskAsync(assistant, "Another reason");
        await ChangeTitleAsync(host, "New title");
        var third = await AskAsync(assistant);

        Assert.Equal(first, second);
        Assert.NotEqual(first, third);
    }

    [Fact]
    public async Task OnlySoManyRequests_MayWait()
    {
        await using var host = await StartAsync(configuration: new() { ["Mcp:MaxWaitingRequests"] = "2" });
        await using var assistant = await host.ConnectAsync();
        await host.AddAsync(Post(43), Post(44));
        var id = await AskAsync(assistant);
        await assistant.GetAsync("request_delete_post", new { postId = 43, reason = "x" });

        var refused = await assistant.CallAsync("request_delete_post", new { postId = 44, reason = "x" });
        await assistant.GetAsync("cancel_request", new { requestId = id });
        var later = await assistant.CallAsync("request_delete_post", new { postId = 44, reason = "x" });

        Assert.Equal("too_many_waiting", refused.Code);
        Assert.False(later.IsError);
    }

    [Fact]
    public async Task AnAssistant_CanCancelItsRequestOnce()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();
        using var browser = await TestBrowser.SignInAsync(host);
        var id = await AskAsync(assistant);

        var cancelled = await assistant.GetAsync("cancel_request", new { requestId = id });
        var again = await assistant.CallAsync("cancel_request", new { requestId = id });
        await browser.ApproveAsync(id);

        Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString());
        Assert.Equal("conflict", again.Code);
        Assert.Equal("Cancelled", (await GetAsync(host, id)).Status);
    }

    [Fact]
    public async Task ARequestOfAnotherUser_IsNotVisible()
    {
        await using var host = await StartAsync();
        var second = await host.AddUserAsync("second");
        await using var mine = await host.ConnectAsync();
        await using var otherToken = await host.ConnectAsync();
        await using var theirs = await host.ConnectAsync(userId: second);
        var id = await AskAsync(mine);

        Assert.Equal("not_found", (await theirs.CallAsync("get_request", new { requestId = id })).Code);
        Assert.Equal("not_found", (await theirs.CallAsync("cancel_request", new { requestId = id })).Code);
        Assert.Equal(0, (await theirs.GetAsync("list_requests")).GetProperty("total").GetInt32());
        Assert.Equal(1, (await otherToken.GetAsync("list_requests")).GetProperty("total").GetInt32());
        Assert.NotEqual(id, await AskAsync(theirs));
    }

    [Fact]
    public async Task WrongArguments_StoreNothing()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();

        var unknown = await assistant.CallAsync("request_delete_post", new { postId = 99, reason = "x" });
        var noReason = await assistant.CallAsync("request_delete_post", new { postId = 42, reason = " " });
        var longReason = await assistant.CallAsync("request_delete_post", new { postId = 42, reason = new string('x', 501) });
        var badStatus = await assistant.CallAsync("list_requests", new { status = "Nope" });

        Assert.Equal("not_found", unknown.Code);
        Assert.Equal("validation_failed", noReason.Code);
        Assert.Equal("validation_failed", longReason.Code);
        Assert.Equal("validation_failed", badStatus.Code);
        Assert.Equal(0, await host.DbAsync(x => x.McpRequests.CountAsync()));
    }

    [Fact]
    public async Task ARevokedToken_CancelsItsRequests()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();
        using var browser = await TestBrowser.SignInAsync(host);
        var id = await AskAsync(assistant);

        await host.WithAsync<McpTokenService>(x => x.RevokeAsync(assistant.TokenId));
        await browser.ApproveAsync(id);

        Assert.Equal("Cancelled", (await GetAsync(host, id)).Status);
        Assert.Equal(1, await host.DbAsync(x => x.Blogs.CountAsync()));
    }

    [Theory]
    [InlineData("revoked")]
    [InlineData("expired")]
    [InlineData("demoted")]
    public async Task TheAsker_IsCheckedAgainBeforeTheAction(string change)
    {
        await using var host = await StartAsync();
        var asker = await host.AddUserAsync("asker");
        await using var assistant = await host.ConnectAsync(userId: asker);
        using var browser = await TestBrowser.SignInAsync(host);
        var id = await AskAsync(assistant);

        if (change == "demoted")
            await host.ChangeUserAsync(asker, (users, user) => users.RemoveFromRoleAsync(user, "Administrators"));
        else
            await host.WithAsync<BlazorBlogsContext>(async x =>
            {
                var token = await x.McpAccessTokens.SingleAsync();
                // Without the service, so that the request itself stays as it is
                if (change == "revoked")
                    token.RevokedUtc = host.Clock.GetUtcNow().UtcDateTime;
                else
                    token.ExpiresUtc = host.Clock.GetUtcNow().UtcDateTime;
                await x.SaveChangesAsync();
            });
        await browser.ApproveAsync(id);

        var request = await GetAsync(host, id);
        Assert.Equal(change == "expired" ? "Done" : "Cancelled", request.Status);
        Assert.Equal(change == "expired" ? 0 : 1, await host.DbAsync(x => x.Blogs.CountAsync()));
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("reject")]
    public async Task TheWebsite_ChecksWhoDecides(string decision)
    {
        await using var host = await StartAsync();
        var former = await host.AddUserAsync("former");
        var reader = await host.AddUserAsync("reader", administrator: false);
        await using var assistant = await host.ConnectAsync();
        var id = await AskAsync(assistant);
        var path = $"/api/assistants/requests/{id}/{decision}";
        using var browser = await TestBrowser.SignInAsync(host);
        using var formerBrowser = await TestBrowser.SignInAsync(host, former);
        using var readerBrowser = await TestBrowser.SignInAsync(host, reader);
        // The cookie still has the role
        await host.ChangeUserAsync(former, (users, user) => users.RemoveFromRoleAsync(user, "Administrators"));

        using var withoutToken = await browser.PostAsync(path, withToken: false);
        using var fromFormer = await formerBrowser.PostAsync(path);
        using var fromReader = await readerBrowser.PostAsync(path);
        using var notSignedIn = await host.CreateClient().PostAsync(path, null);
        using var unknown = await browser.PostAsync($"/api/assistants/requests/{Guid.NewGuid()}/{decision}");

        Assert.Equal(HttpStatusCode.BadRequest, withoutToken.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, fromFormer.StatusCode);
        Assert.NotEqual(HttpStatusCode.SeeOther, fromReader.StatusCode);
        Assert.NotEqual(HttpStatusCode.SeeOther, notSignedIn.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("Waiting", (await GetAsync(host, id)).Status);
    }

    [Fact]
    public async Task ALongValue_IsCutInThePreview()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();
        await host.AddAsync(Post(43, new string('x', 50_000)));

        var id = (await assistant.GetAsync("request_delete_post", new { postId = 43, reason = "x" })).GetProperty("requestId").GetGuid();

        var content = (await GetAsync(host, id)).Changes.Single(x => x.Label.StartsWith("Content")).Before;
        Assert.InRange(content.Length, 4000, 4100);
        Assert.Contains("50000 characters", content);
    }

    [Fact]
    public async Task ACategory_IsDeletedAfterApproval()
    {
        await using var host = await StartAsync();
        await using var assistant = await host.ConnectAsync();
        using var browser = await TestBrowser.SignInAsync(host);
        await host.AddAsync(new Categorys { CategoryId = 5, Title = "Garden", Description = "Plants" }, new BlogCategory { BlogId = 42, CategoryId = 5 });

        var asked = await assistant.GetAsync("request_delete_category", new { categoryId = 5, reason = "Not used" });
        Assert.Equal(1, await host.DbAsync(x => x.Categorys.CountAsync()));
        await browser.ApproveAsync(asked.GetProperty("requestId").GetGuid());

        Assert.Contains("1 posts", asked.GetProperty("warnings")[0].GetString());
        Assert.Equal(0, await host.DbAsync(x => x.Categorys.CountAsync()));
        Assert.Equal(1, await host.DbAsync(x => x.Blogs.CountAsync()));
    }

    private static async Task<McpTestHost> StartAsync(
        TestAction? action = null,
        Dictionary<string, string?>? configuration = null)
    {
        var host = await McpTestHost.StartAsync(configuration, services =>
        {
            if (action is not null)
                services.AddKeyedSingleton<IMcpRequestAction>("test", action);
        });
        await host.AddAsync(Post(42));
        return host;
    }

    private static Blogs Post(int id, string content = "<p>Content</p>") => new()
    {
        BlogId = id,
        BlogTitle = "Garden news",
        BlogSummary = "",
        BlogContent = content,
        BlogUserName = "jane",
        BlogDate = new DateTime(2026, 5, 4)
    };

    private static async Task<Guid> AskAsync(TestAssistant assistant, string reason = "Duplicate") =>
        (await assistant.GetAsync("request_delete_post", new { postId = 42, reason })).GetProperty("requestId").GetGuid();

    private static async Task<Guid> AskForTestAsync(McpTestHost host)
    {
        var token = await host.CreateTokenAsync();
        var caller = new McpCaller(host.AdministratorId, "admin", token.TokenId, "Test", McpAccess.Full, "", "https://localhost/");
        return (await host.WithAsync<McpRequestService, McpRequestInfo>(
            x => x.CreateAsync(caller, "test", new { }, "reason", default))).RequestId;
    }

    private static Task<McpRequestInfo> GetAsync(McpTestHost host, Guid id) =>
        host.WithAsync<McpRequestService, McpRequestInfo>(x => x.GetAsync(id, null, default));

    private static Task ChangeTitleAsync(McpTestHost host, string title) => host.WithAsync<BlazorBlogsContext>(async x =>
    {
        (await x.Blogs.SingleAsync()).BlogTitle = title;
        await x.SaveChangesAsync();
    });

    private sealed class TestAction : IMcpRequestAction
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? Gate { get; init; }
        public Exception? Error { get; init; }
        public int Runs;
        public bool SawCancellation { get; private set; }

        public Task<RequestPreview> PreviewAsync(JsonElement arguments, CancellationToken ct) =>
            Task.FromResult(new RequestPreview("Test", null, [], [], RequestPreview.NoState));

        public async Task<RequestOutcome> RunAsync(JsonElement arguments, RequestRunContext context, CancellationToken ct)
        {
            Interlocked.Increment(ref Runs);
            Started.TrySetResult();
            if (Gate is not null)
                await Gate.Task;
            SawCancellation = ct.IsCancellationRequested;
            return Error is null ? new RequestOutcome(null) : throw Error;
        }
    }
}
