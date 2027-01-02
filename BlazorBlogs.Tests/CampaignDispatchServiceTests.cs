using System.Text.Json;
using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using BlazorBlogs.Mcp;
using BlazorBlogs.Mcp.Requests;
using BlazorBlogs.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlazorBlogs.Tests;

public sealed class CampaignDispatchServiceTests
{
    [Fact]
    public async Task ACampaign_IsCreatedOnceAndSendsNothing()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 2);

        var first = await site.Assistant.GetAsync("create_campaign", new { newsletterId = CampaignSite.NewsletterId });
        var second = await site.Assistant.GetAsync("create_campaign", new { newsletterId = CampaignSite.NewsletterId });
        var list = await site.Assistant.GetAsync("list_campaigns", new { newsletterId = CampaignSite.NewsletterId });
        var unknown = await site.Assistant.CallAsync("create_campaign", new { newsletterId = 99 });

        Assert.Equal(first.GetProperty("campaignId").GetInt32(), second.GetProperty("campaignId").GetInt32());
        Assert.Equal(2, first.GetProperty("remaining").GetInt32());
        Assert.Equal(2, list.GetProperty("campaigns").GetArrayLength());
        Assert.Equal("not_found", unknown.Code);
        Assert.Empty(site.Mail.Messages);
    }

    [Fact]
    public async Task ACampaign_CountsWithoutShowingAddressesOrChangingAnything()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 5);
        await site.Host.AddAsync(
            new AspNetUsers { Id = "no", Email = "no@example.com", EmailConfirmed = true, NewsletterSubscriber = false },
            new AspNetUsers { Id = "new", Email = "new@example.com", EmailConfirmed = false, NewsletterSubscriber = true },
            Log("reader00", "Email Sent"),
            Log("reader01", "Email Sending"),
            Log("reader02", "Error:SendMailAsync"),
            Log("reader03", "Error:SendMailAsync"),
            Log("reader03", "Email Sent"));

        var campaign = await site.Assistant.GetAsync("get_campaign", new { campaignId = CampaignSite.CampaignId });

        Assert.Equal(2, campaign.GetProperty("sent").GetInt32());
        Assert.Equal(1, campaign.GetProperty("failed").GetInt32());
        Assert.Equal(1, campaign.GetProperty("stuck").GetInt32());
        Assert.Equal(2, campaign.GetProperty("remaining").GetInt32());
        Assert.DoesNotContain("@", campaign.GetRawText());
        Assert.True(await site.Host.DbAsync(x => x.AspNetUsers.AllAsync(y => y.NewsletterToken == null)));
    }

    [Fact]
    public async Task FortyFiveSubscribers_GetOneEmailEachInThreeBatches()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 45);
        var notYet = await site.SendAsync();
        var id = await site.AskAsync();
        var waiting = await site.SendAsync();
        await site.Browser.ApproveAsync(id);
        var approved = await site.GetRequestAsync(id);

        var batches = new[] { await site.SendAsync(), await site.SendAsync(), await site.SendAsync() };
        var after = await site.SendAsync();
        var done = await site.GetRequestAsync(id);

        Assert.Equal("needs_approval", notYet.Code);
        Assert.Equal("needs_approval", waiting.Code);
        Assert.Equal("Approved", approved.Status);
        Assert.Empty(batches.Where(x => x.IsError));
        Assert.Equal([20, 20, 5], batches.Select(x => x.Json.GetProperty("sent").GetInt32()));
        Assert.Equal([25, 5, 0], batches.Select(x => x.Json.GetProperty("remaining").GetInt32()));
        Assert.Equal([false, false, true], batches.Select(x => x.Json.GetProperty("finished").GetBoolean()));
        Assert.Equal("batch_full", batches[0].Json.GetProperty("stoppedBecause").GetString());
        Assert.False(batches[2].Json.TryGetProperty("stoppedBecause", out _));
        Assert.Equal("needs_approval", after.Code);
        Assert.Equal("Done", done.Status);
        Assert.Equal(45, JsonDocument.Parse(done.ResultJson).RootElement.GetProperty("sent").GetInt32());
        Assert.Equal(Enumerable.Range(0, 45).Select(Address), site.Mail.Recipients.Order());
        Assert.All(site.Mail.Messages, x => Assert.Contains("List-Unsubscribe: <https://blog.example.com/", x));
    }

    [Fact]
    public async Task TheApproval_SendsNothingAndShowsWhatIsSent()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 3);

        var id = await site.AskAsync();
        var second = await site.AskAsync("Another reason");
        await site.Browser.ApproveAsync(id);
        var third = await site.AskAsync("A third reason");

        var request = await site.GetRequestAsync(id);
        Assert.Equal(id, second);
        Assert.Equal(id, third);
        Assert.Equal("Send campaign 3 \"May news\" to 3 subscribers", request.Summary);
        Assert.Contains(request.Changes, x => x is { Label: "Recipients", Before: "3" });
        Assert.Contains("3 people", request.Warnings[0]);
        Assert.Empty(site.Mail.Messages);
    }

    [Fact]
    public async Task AnApprovalOfAnotherUser_IsNotUsed()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 1);
        var second = await site.Host.AddUserAsync("second");
        await using var other = await site.Host.ConnectAsync(userId: second);
        await site.Browser.ApproveAsync(await site.AskAsync());

        var reply = await other.CallAsync("send_campaign_batch", new { campaignId = CampaignSite.CampaignId });

        Assert.Equal("needs_approval", reply.Code);
        Assert.Empty(site.Mail.Messages);
    }

    [Fact]
    public async Task AChangedText_NeedsANewApproval()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 2);
        await site.Browser.ApproveAsync(await site.AskAsync());
        await SetTextAsync(site, "<p>Other</p>");

        var reply = await site.SendAsync();

        Assert.Equal("needs_approval", reply.Code);
        Assert.Contains("changed", reply.Message);
        Assert.Empty(site.Mail.Messages);
    }

    [Fact]
    public async Task ACancelledOrOldApproval_CannotBeUsed()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 2);
        var first = await site.AskAsync();
        await site.Browser.ApproveAsync(first);
        await site.Assistant.GetAsync("cancel_request", new { requestId = first });
        var cancelled = await site.SendAsync();
        var second = await site.AskAsync();
        await site.Browser.ApproveAsync(second);
        site.Host.Clock.Advance(TimeSpan.FromHours(25));

        var old = await site.SendAsync();

        Assert.Equal("needs_approval", cancelled.Code);
        Assert.Equal("needs_approval", old.Code);
        Assert.Equal("Expired", (await site.GetRequestAsync(second)).Status);
        Assert.Empty(site.Mail.Messages);
    }

    [Fact]
    public async Task ARevokedToken_StopsTheCampaignForTheOtherTokenToo()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 2);
        await using var other = await site.Host.ConnectAsync();
        await site.Browser.ApproveAsync(await site.AskAsync());
        await site.Host.WithAsync<McpTokenService>(x => x.RevokeAsync(site.Assistant.TokenId));

        var reply = await other.CallAsync("send_campaign_batch", new { campaignId = CampaignSite.CampaignId });

        Assert.Equal("needs_approval", reply.Code);
        Assert.Empty(site.Mail.Messages);
    }

    [Fact]
    public async Task AddressesThatAlwaysFail_DoNotBlockTheOthers()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 8);
        site.Mail.Refuses = x => x is "reader00@example.com" or "reader01@example.com";
        var id = await site.AskAsync();
        await site.Browser.ApproveAsync(id);

        var first = await site.SendAsync(4);
        var second = await site.SendAsync(4);
        var request = await site.GetRequestAsync(id);
        var again = await site.AskAsync();
        await site.Browser.ApproveAsync(again);
        site.Mail.Refuses = _ => false;
        var third = await site.SendAsync(4);

        Assert.Equal(2, first.Json.GetProperty("failed").GetInt32());
        Assert.Equal(4, first.Json.GetProperty("remaining").GetInt32());
        Assert.True(second.Json.GetProperty("finished").GetBoolean());
        Assert.Equal("Done", request.Status);
        Assert.Equal(2, third.Json.GetProperty("sent").GetInt32());
        Assert.Equal("Done", (await site.GetRequestAsync(again)).Status);
        Assert.Equal(Enumerable.Range(0, 8).Select(Address), site.Mail.Recipients.Order());
    }

    [Fact]
    public async Task AddressesThatFailedEarlier_ComeLast()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 4);
        await site.Host.AddAsync(Log("reader00", "Error:SendMailAsync"));
        await site.Browser.ApproveAsync(await site.AskAsync());

        await site.SendAsync();

        Assert.Equal("reader00@example.com", site.Mail.Recipients[^1]);
        Assert.Equal(4, site.Mail.Recipients.Count);
    }

    [Fact]
    public async Task ABrokenMailServer_EndsInFailedAndNobodyIsLeftOutLater()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 10);
        site.Mail.Refuses = _ => true;
        var id = await site.AskAsync();
        await site.Browser.ApproveAsync(id);

        var first = await site.SendAsync();
        var between = await site.GetRequestAsync(id);
        var second = await site.SendAsync();
        var failed = await site.GetRequestAsync(id);
        var third = await site.SendAsync();
        site.Mail.Refuses = _ => false;
        var again = await site.AskAsync();
        await site.Browser.ApproveAsync(again);
        var repaired = await site.SendAsync();

        Assert.Equal(3, first.Json.GetProperty("failed").GetInt32());
        Assert.Equal("mail_errors", first.Json.GetProperty("stoppedBecause").GetString());
        Assert.StartsWith("Stop.", first.Json.GetProperty("next").GetString());
        Assert.Equal("Approved", between.Status);
        Assert.Equal("mail_errors", second.Json.GetProperty("stoppedBecause").GetString());
        Assert.Equal("Failed", failed.Status);
        Assert.Equal("needs_approval", third.Code);
        Assert.Equal(10, repaired.Json.GetProperty("sent").GetInt32());
        Assert.Equal(Enumerable.Range(0, 10).Select(Address), site.Mail.Recipients.Order());
    }

    [Fact]
    public async Task ACampaignWhereNobodyGotAnEmail_IsNotDone()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 2);
        site.Mail.Refuses = _ => true;
        var id = await site.AskAsync();
        await site.Browser.ApproveAsync(id);

        var batch = await site.SendAsync();

        Assert.Equal(0, batch.Json.GetProperty("remaining").GetInt32());
        Assert.Equal("Failed", (await site.GetRequestAsync(id)).Status);
    }

    [Fact]
    public async Task ABatch_StopsAfterSomeTime()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 20);
        site.Mail.Accepted = _ => site.Host.Clock.Advance(TimeSpan.FromSeconds(10));
        await site.Browser.ApproveAsync(await site.AskAsync());

        var batch = await site.SendAsync();

        Assert.Equal("time", batch.Json.GetProperty("stoppedBecause").GetString());
        Assert.Equal(5, batch.Json.GetProperty("sent").GetInt32());
        Assert.Equal(15, batch.Json.GetProperty("remaining").GetInt32());
    }

    [Fact]
    public async Task AnAssistantThatLeaves_StopsTheBatchButEachEmailIsRecorded()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 5);
        using var gone = new CancellationTokenSource();
        site.Mail.Accepted = _ =>
        {
            if (site.Mail.Recipients.Count == 2)
                gone.Cancel();
        };

        var batch = await site.Host.WithAsync<CampaignDispatchService, CampaignBatchResult>(async x =>
            await x.SendBatchAsync(
                CampaignSite.CampaignId,
                (await x.GetContentAsync(CampaignSite.CampaignId, default)).Hash,
                0,
                20,
                () => Task.FromResult(true),
                _ => Task.CompletedTask,
                gone.Token));

        Assert.Equal(new CampaignBatchResult(2, 0, 3, false, "disconnected"), batch);
        Assert.Equal(2, await site.Host.DbAsync(x => x.NewslettersLogs.CountAsync(y => y.LogType == "Email Sent")));
        Assert.Equal(0, await site.Host.DbAsync(x => x.NewslettersLogs.CountAsync(y => y.LogType != "Email Sent")));
    }

    [Theory]
    [InlineData("cancelled", "Cancelled")]
    [InlineData("token revoked", "Cancelled")]
    [InlineData("other token revoked", "Approved")]
    [InlineData("role removed", "Approved")]
    [InlineData("turned off", "Approved")]
    public async Task AnApprovalThatEndsDuringABatch_StopsItBeforeTheNextEmail(string change, string status)
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 5);
        await using var other = await site.Host.ConnectAsync();
        var id = await site.AskAsync();
        await site.Browser.ApproveAsync(id);
        site.Mail.Accepted = _ =>
        {
            if (site.Mail.Recipients.Count == 2)
                Task.Run(ChangeAsync).GetAwaiter().GetResult();
        };

        var batch = change == "other token revoked"
            ? await other.CallAsync("send_campaign_batch", new { campaignId = CampaignSite.CampaignId })
            : await site.SendAsync();

        Assert.False(batch.IsError, batch.Message);
        Assert.Equal(2, batch.Json.GetProperty("sent").GetInt32());
        Assert.Equal(3, batch.Json.GetProperty("remaining").GetInt32());
        Assert.Equal("approval_ended", batch.Json.GetProperty("stoppedBecause").GetString());
        Assert.StartsWith("Stop.", batch.Json.GetProperty("next").GetString());
        Assert.Equal(2, site.Mail.Recipients.Count);
        Assert.Equal(2, await site.Host.DbAsync(x => x.NewslettersLogs.CountAsync(y => y.LogType == "Email Sent")));
        // The two emails are counted, also if the request has ended in the meantime
        var request = await site.GetRequestAsync(id);
        Assert.Equal(status, request.Status);
        Assert.Equal(status == "Cancelled" ? "{\"sent\":2,\"failed\":0}" : null, request.ResultJson);
        Assert.Contains("\"sent\":2", await site.Host.DbAsync(x => x.McpRequests.Select(y => y.ProgressJson).SingleAsync()));

        async Task ChangeAsync()
        {
            switch (change)
            {
                case "cancelled":
                    Assert.True(await site.Host.WithAsync<McpRequestService, bool>(x => x.CancelAsync(id, null, default)));
                    break;
                case "token revoked":
                    await site.Host.WithAsync<McpTokenService>(x => x.RevokeAsync(site.Assistant.TokenId));
                    break;
                case "other token revoked":
                    await site.Host.WithAsync<McpTokenService>(x => x.RevokeAsync(other.TokenId));
                    break;
                case "role removed":
                    await site.Host.ChangeUserAsync(site.Host.AdministratorId, (users, user) =>
                        users.RemoveFromRoleAsync(user, UserAdministrationService.AdministratorsRole));
                    break;
                default:
                    await site.Host.SetSettingAsync("McpEnabled", "False");
                    break;
            }
        }
    }

    [Fact]
    public async Task TheNumbersOfABatch_AreSavedBeforeAnotherBatchCanStart()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 2);
        var registry = site.Host.Services.GetRequiredService<CampaignSendRegistry>();
        var saved = new List<(CampaignBatchResult Batch, bool IsHeld)>();

        var batch = await site.Host.WithAsync<CampaignDispatchService, CampaignBatchResult>(async x =>
            await x.SendBatchAsync(
                CampaignSite.CampaignId,
                (await x.GetContentAsync(CampaignSite.CampaignId, default)).Hash,
                0,
                20,
                () => Task.FromResult(true),
                result =>
                {
                    saved.Add((result, registry.IsActive(CampaignSite.CampaignId)));
                    return Task.CompletedTask;
                },
                default));

        Assert.Equal((batch, true), Assert.Single(saved));
        Assert.False(registry.IsActive(CampaignSite.CampaignId));
    }

    [Fact]
    public async Task TwoAssistantsAtTheSameTime_CountEveryEmailOnce()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 12);
        await using var other = await site.Host.ConnectAsync();
        var id = await site.AskAsync();
        await site.Browser.ApproveAsync(id);

        async Task SendAllAsync(TestAssistant assistant)
        {
            while (true)
            {
                var reply = await assistant.CallAsync("send_campaign_batch", new { campaignId = CampaignSite.CampaignId, maxRecipients = 1 });
                if (reply.Code == "needs_approval")
                    return;
                Assert.Contains(reply.Code, new[] { null, "busy" });
                // A token may only call so many tools in a minute
                if (reply.IsError)
                    await Task.Delay(100);
            }
        }
        await Task.WhenAll(SendAllAsync(site.Assistant), SendAllAsync(other));

        var request = await site.GetRequestAsync(id);
        Assert.Equal("Done", request.Status);
        Assert.Equal("{\"sent\":12,\"failed\":0}", request.ResultJson);
        Assert.Equal(Enumerable.Range(0, 12).Select(Address), site.Mail.Recipients.Order());
    }

    [Fact]
    public async Task AnotherAdministrator_IsToldAboutTheOpenRequest()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 1);
        var second = await site.Host.AddUserAsync("second");
        await using var other = await site.Host.ConnectAsync(userId: second);
        var id = await site.AskAsync();
        Task<ToolReply> AskAsync() =>
            other.CallAsync("request_campaign_send", new { campaignId = CampaignSite.CampaignId, reason = "x" });

        var waiting = await AskAsync();
        await site.Browser.ApproveAsync(id);
        var approved = await AskAsync();
        await site.Assistant.GetAsync("cancel_request", new { requestId = id });
        var free = await AskAsync();

        Assert.Equal("conflict", waiting.Code);
        Assert.Contains("Assistants page", waiting.Message);
        Assert.DoesNotContain(id.ToString(), waiting.Message);
        Assert.Equal("conflict", approved.Code);
        Assert.Equal("Waiting", free.Json.GetProperty("status").GetString());
    }

    [Fact]
    public async Task ARequestForAnOlderText_IsNotReused()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 1);
        var first = await site.AskAsync();
        await SetTextAsync(site, "<p>It opens in June.</p>");
        var second = await site.AskAsync();
        var again = await site.AskAsync();

        await site.Browser.ApproveAsync(first);
        await site.Browser.ApproveAsync(second);
        await site.SendAsync();

        Assert.NotEqual(first, second);
        Assert.Equal(second, again);
        Assert.Equal("Stale", (await site.GetRequestAsync(first)).Status);
        Assert.Equal("Done", (await site.GetRequestAsync(second)).Status);
        Assert.Single(site.Mail.Messages);
    }

    [Fact]
    public async Task OfTwoApprovals_TheOneForTheStoredTextIsUsed()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 1);
        var may = await site.AskAsync();
        await site.Browser.ApproveAsync(may);
        await SetTextAsync(site, "<p>It opens in June.</p>");
        var june = await site.AskAsync();
        await site.Browser.ApproveAsync(june);
        await SetTextAsync(site, "<p>It opens in May.</p>");

        var batch = await site.SendAsync();

        Assert.False(batch.IsError, batch.Message);
        Assert.Equal("Done", (await site.GetRequestAsync(may)).Status);
        Assert.Equal("Approved", (await site.GetRequestAsync(june)).Status);
        Assert.Single(site.Mail.Messages);
    }

    [Fact]
    public async Task ATextThatChangesWhileItIsApproved_IsNotTheApprovedOne()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 1);
        var arguments = McpJson.ToElement(new { campaignId = CampaignSite.CampaignId });

        await site.Host.WithAsync<IServiceProvider>(async services =>
        {
            var action = services.GetRequiredKeyedService<IMcpRequestAction>("campaign_send");
            var approved = await action.PreviewAsync(arguments, default);
            await SetTextAsync(site, "<p>Other</p>");

            var outcome = await action.RunAsync(arguments, new RequestRunContext("", "", "", "", approved.StateHash), default);

            Assert.Equal(approved.StateHash, Assert.IsType<CampaignProgress>(outcome.Result).ContentHash);
        });
    }

    [Fact]
    public async Task ACampaignThatTheWebsiteSends_IsBusy()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 2);
        await site.Browser.ApproveAsync(await site.AskAsync());
        var registry = site.Host.Services.GetRequiredService<CampaignSendRegistry>();

        ToolReply busy;
        using (registry.TryBegin(CampaignSite.CampaignId))
            busy = await site.SendAsync();
        var free = await site.SendAsync();

        Assert.Equal("busy", busy.Code);
        Assert.Equal(2, free.Json.GetProperty("sent").GetInt32());
        Assert.False(registry.IsActive(CampaignSite.CampaignId));
    }

    [Theory]
    [InlineData("NewsletterEnabled", "False", "newsletter_off")]
    [InlineData("SMTPServer", "", "not_configured")]
    [InlineData("SMTPFromEmail", "", "not_configured")]
    [InlineData("SiteBaseUrl", "", "not_configured")]
    public async Task AMissingSetting_StopsTheRequestAndTheBatch(string setting, string value, string code)
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 2);
        await site.Browser.ApproveAsync(await site.AskAsync());
        await site.Host.SetSettingAsync(setting, value);

        var batch = await site.SendAsync();
        var send = await site.Assistant.CallAsync("request_campaign_send", new { campaignId = CampaignSite.CampaignId, reason = "x" });
        var test = await site.Assistant.CallAsync("request_campaign_test", new { campaignId = CampaignSite.CampaignId, reason = "x" });

        Assert.All([batch, send, test], x => Assert.Equal(code, x.Code));
        Assert.Empty(site.Mail.Messages);
    }

    [Fact]
    public async Task ATestEmail_GoesToTheSenderAddressAndIsNotCounted()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 2);

        var asked = await site.Assistant.GetAsync(
            "request_campaign_test", new { campaignId = CampaignSite.CampaignId, reason = "See how it looks" });
        Assert.Empty(site.Mail.Messages);
        await site.Browser.ApproveAsync(asked.GetProperty("requestId").GetGuid());

        Assert.Equal("Done", (await site.GetRequestAsync(asked.GetProperty("requestId").GetGuid())).Status);
        Assert.Equal(["site@example.com"], site.Mail.Recipients);
        Assert.Equal(0, await site.Host.DbAsync(x => x.NewslettersLogs.CountAsync()));
    }

    [Fact]
    public async Task ATestEmailThatFails_SaysWhy()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 2);
        site.Mail.Refuses = _ => true;
        var asked = await site.Assistant.GetAsync(
            "request_campaign_test", new { campaignId = CampaignSite.CampaignId, reason = "x" });

        await site.Browser.ApproveAsync(asked.GetProperty("requestId").GetGuid());

        var request = await site.GetRequestAsync(asked.GetProperty("requestId").GetGuid());
        Assert.Equal("Failed", request.Status);
        Assert.Contains("no such mailbox", request.Error);
    }

    [Fact]
    public async Task ADeletedNewsletter_TakesItsCampaignsAlong()
    {
        await using var site = await CampaignSite.StartAsync(subscribers: 2);
        await site.Host.AddAsync(Log("reader00", "Email Sent"));
        var registry = site.Host.Services.GetRequiredService<CampaignSendRegistry>();
        async Task<Guid> AskAsync() => (await site.Assistant.GetAsync(
            "request_delete_newsletter", new { newsletterId = CampaignSite.NewsletterId, reason = "Old" })).GetProperty("requestId").GetGuid();

        var first = await AskAsync();
        using (registry.TryBegin(CampaignSite.CampaignId))
            await site.Browser.ApproveAsync(first);
        var whileSending = await site.Host.DbAsync(x => x.Newsletters.CountAsync());
        var second = await AskAsync();
        await site.Browser.ApproveAsync(second);

        Assert.Equal("Failed", (await site.GetRequestAsync(first)).Status);
        Assert.Equal(1, whileSending);
        Assert.Equal("Done", (await site.GetRequestAsync(second)).Status);
        Assert.Contains("1 campaigns", (await site.GetRequestAsync(second)).Warnings[0]);
        Assert.Equal(0, await site.Host.DbAsync(x => x.Newsletters.CountAsync()));
        Assert.Equal(0, await site.Host.DbAsync(x => x.NewslettersCampain.CountAsync()));
        Assert.Equal(0, await site.Host.DbAsync(x => x.NewslettersLogs.CountAsync()));
    }

    private static Task SetTextAsync(CampaignSite site, string html) => site.Host.WithAsync<BlazorBlogsContext>(async x =>
    {
        (await x.Newsletters.SingleAsync()).NewsletterContent = html;
        await x.SaveChangesAsync();
    });

    private static string Address(int number) => $"reader{number:00}@example.com";

    private static NewslettersLogs Log(string name, string type) => new()
    {
        NewsletterCampainId = CampaignSite.CampaignId,
        UserName = $"{name}@example.com",
        LogType = type,
        LogDetails = ""
    };

    private sealed class CampaignSite(McpTestHost host, LoopbackSmtpServer mail, TestAssistant assistant, TestBrowser browser)
        : IAsyncDisposable
    {
        public const int NewsletterId = 7;
        public const int CampaignId = 3;

        public McpTestHost Host => host;
        public LoopbackSmtpServer Mail => mail;
        public TestAssistant Assistant => assistant;
        public TestBrowser Browser => browser;

        public static async Task<CampaignSite> StartAsync(int subscribers)
        {
            var host = await McpTestHost.StartAsync();
            var mail = new LoopbackSmtpServer();
            await host.SetSettingAsync("SMTPServer", mail.Address);
            await host.SetSettingAsync("SMTPFromEmail", "site@example.com");
            await host.SetSettingAsync("SiteBaseUrl", "https://blog.example.com");
            await host.AddAsync(
                new Newsletters
                {
                    Id = NewsletterId,
                    NewsletterTitle = "May news",
                    NewsletterContent = "<p>It opens in May.</p>",
                    NewsletterDate = new DateTime(2026, 5, 4)
                },
                new NewslettersCampain { Id = CampaignId, NewsletterId = NewsletterId, NewsletterCampainName = "First" });
            await host.AddAsync(Enumerable.Range(0, subscribers).Select(x => (object)new AspNetUsers
            {
                Id = $"reader{x:00}",
                UserName = $"reader{x:00}",
                Email = Address(x),
                EmailConfirmed = true,
                NewsletterSubscriber = true
            }).ToArray());
            var assistant = await host.ConnectAsync();
            var browser = await TestBrowser.SignInAsync(host);
            host.Clock.SkipWaiting = true;
            return new CampaignSite(host, mail, assistant, browser);
        }

        public async Task<Guid> AskAsync(string reason = "Time for the news") =>
            (await assistant.GetAsync("request_campaign_send", new { campaignId = CampaignId, reason }))
                .GetProperty("requestId").GetGuid();

        public Task<ToolReply> SendAsync(int? maxRecipients = null) => assistant.CallAsync(
            "send_campaign_batch",
            maxRecipients is null ? new { campaignId = CampaignId } : new { campaignId = CampaignId, maxRecipients });

        public Task<McpRequestInfo> GetRequestAsync(Guid id) =>
            host.WithAsync<McpRequestService, McpRequestInfo>(x => x.GetAsync(id, null, default));

        public async ValueTask DisposeAsync()
        {
            browser.Dispose();
            await assistant.DisposeAsync();
            await host.DisposeAsync();
            await mail.DisposeAsync();
        }
    }
}
