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
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BlazorBlogs.Tests;

/// <summary>The request_ tools of each area: nothing changes before the approval, and the right thing after it.</summary>
public sealed class McpRequestActionTests
{
    // Media

    [Fact]
    public async Task AMediaFolder_IsDeletedAfterApproval()
    {
        await using var site = await TestSite.StartAsync();
        await site.Assistant.GetAsync("create_media_folder", new { name = "trip" });
        await SaveImageAsync(site, "a.png");
        await SaveImageAsync(site, "b.png");
        await site.Host.AddAsync(new Blogs
        {
            BlogId = 1, BlogTitle = "", BlogSummary = "", BlogUserName = "", BlogContent = "<img src=\"uploads/trip/a.png\">"
        });

        var id = await site.AskAsync("request_delete_media", new { path = "uploads/trip/", reason = "Old" });
        var request = await site.GetRequestAsync(id);
        Assert.Equal(1, (await site.Assistant.GetAsync("list_media")).GetProperty("total").GetInt32());
        await site.Browser.ApproveAsync(id);

        Assert.Equal("Delete the folder uploads/trip with 2 files", request.Summary);
        Assert.Contains("still used", request.Warnings[0]);
        Assert.Contains(request.Changes, x => x is { Label: "Used in", Before: "posts 1" });
        Assert.Contains("uploads/trip/b.png", request.Changes.Single(x => x.Label == "Files").Before);
        Assert.Equal("Done", (await site.GetRequestAsync(id)).Status);
        Assert.Equal(0, (await site.Assistant.GetAsync("list_media")).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task AFolderWithANewFile_MakesTheRequestStale()
    {
        await using var site = await TestSite.StartAsync();
        await site.Assistant.GetAsync("create_media_folder", new { name = "trip" });
        var id = await site.AskAsync("request_delete_media", new { path = "uploads/trip", reason = "Old" });
        await SaveImageAsync(site, "new.png");

        await site.Browser.ApproveAsync(id);

        Assert.Equal("Stale", (await site.GetRequestAsync(id)).Status);
        Assert.Equal(1, (await site.Assistant.GetAsync("list_media")).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task AFolderWithANewEmptyFolder_MakesTheRequestStale()
    {
        await using var site = await TestSite.StartAsync();
        await site.Assistant.GetAsync("create_media_folder", new { name = "trip" });
        await site.Assistant.GetAsync("create_media_folder", new { parent = "uploads/trip", name = "day 1" });
        var first = await site.AskAsync("request_delete_media", new { path = "uploads/trip", reason = "Old" });
        await site.Assistant.GetAsync("create_media_folder", new { parent = "uploads/trip", name = "day 2" });
        var second = await site.AskAsync("request_delete_media", new { path = "uploads/trip", reason = "Old" });

        await site.Browser.ApproveAsync(first);
        var kept = await site.Assistant.GetAsync("list_media", new { folder = "uploads/trip" });
        await site.Browser.ApproveAsync(second);

        Assert.Equal("Stale", (await site.GetRequestAsync(first)).Status);
        Assert.Equal(2, kept.GetProperty("total").GetInt32());
        var request = await site.GetRequestAsync(second);
        Assert.Equal("uploads/trip/day 1\nuploads/trip/day 2", request.Changes.Single(x => x.Label == "Folders in it").Before);
        Assert.Equal("Done", request.Status);
    }

    [Fact]
    public async Task APictureThatIsUsedInTheMeantime_MakesTheRequestStale()
    {
        await using var site = await TestSite.StartAsync();
        await site.Assistant.GetAsync("create_media_folder", new { name = "trip" });
        await SaveImageAsync(site, "a.png");
        var id = await site.AskAsync("request_delete_media", new { path = "uploads/trip/a.png", reason = "Not used" });
        await site.Host.AddAsync(new Blogs
        {
            BlogId = 1, BlogTitle = "", BlogSummary = "", BlogUserName = "", BlogContent = "<img src=\"uploads/trip/a.png\">"
        });

        await site.Browser.ApproveAsync(id);

        Assert.Equal("Stale", (await site.GetRequestAsync(id)).Status);
        Assert.Equal(1, (await site.Assistant.GetAsync("list_media", new { folder = "uploads/trip" })).GetProperty("total").GetInt32());
    }

    [Theory]
    [InlineData("uploads", "validation_failed")]
    [InlineData("uploads/../themes", "validation_failed")]
    [InlineData("uploads/none.png", "not_found")]
    public async Task AWrongMediaPath_StoresNoRequest(string path, string code)
    {
        await using var site = await TestSite.StartAsync();

        var reply = await site.Assistant.CallAsync("request_delete_media", new { path, reason = "x" });

        Assert.Equal(code, reply.Code);
        Assert.Equal(0, await site.Host.DbAsync(x => x.McpRequests.CountAsync()));
    }

    // Downloads

    [Fact]
    public async Task ADownload_CanBeChangedListedAndDeleted()
    {
        await using var site = await TestSite.StartAsync();
        await AddDownloadAsync(site);
        var file = Path.Combine(site.Host.UserContent, "private", "downloads", "stored.zip");

        var read = await site.Assistant.GetAsync("get_download", new { downloadId = 8 });
        var version = read.GetProperty("version").GetString();
        var changed = await site.Assistant.GetAsync(
            "update_download", new { downloadId = 8, version, price = 9.999, description = "New" });
        var stale = await site.Assistant.CallAsync("update_download", new { downloadId = 8, version, title = "x" });
        var bad = await site.Assistant.CallAsync(
            "update_download", new { downloadId = 8, version = changed.GetProperty("version").GetString(), price = -1 });
        var list = await site.Assistant.GetAsync("list_downloads");
        var before = await site.Host.DbAsync(x => x.McpAuditLog.Where(y => y.Tool == "update_download" && y.Outcome == "Ok").Select(y => y.BeforeJson).SingleAsync());
        var id = await site.AskAsync("request_delete_download", new { downloadId = 8, reason = "Old" });
        Assert.True(File.Exists(file));
        await site.Browser.ApproveAsync(id);

        Assert.Equal(10.00m, changed.GetProperty("price").GetDecimal());
        Assert.Equal("Plan", changed.GetProperty("title").GetString());
        Assert.Equal("stale", stale.Code);
        Assert.Equal("validation_failed", bad.Code);
        Assert.Equal(1, list.GetProperty("total").GetInt32());
        Assert.Contains("\"description\":\"Old\"", before);
        Assert.Equal("Done", (await site.GetRequestAsync(id)).Status);
        Assert.Equal(0, await site.Host.DbAsync(x => x.Files.CountAsync()));
        Assert.Equal(0, await site.Host.DbAsync(x => x.FilePurchases.CountAsync()));
        Assert.False(File.Exists(file));
    }

    // The Downloads page keeps its services, and with them what it has saved before
    [Fact]
    public async Task ThePageOfTheDownloads_CanSetAnEarlierValueAgain()
    {
        await using var site = await TestSite.StartAsync();
        await AddDownloadAsync(site);

        await site.Host.WithAsync<DownloadAdministrationService>(async page =>
        {
            async Task SaveAsync(decimal price) => await page.UpdateAsync(
                8, (await page.GetAsync(8, default)).Version, new DownloadPatch("Plan", price, "Old"), _ => Task.CompletedTask, default);

            await SaveAsync(6);
            var version = (await site.Assistant.GetAsync("get_download", new { downloadId = 8 })).GetProperty("version").GetString();
            await site.Assistant.GetAsync("update_download", new { downloadId = 8, version, price = 9 });
            await SaveAsync(6);
        });

        Assert.Equal(6, await site.Host.DbAsync(x => x.Files.Select(y => y.Price).SingleAsync()));
    }

    [Theory]
    [InlineData("Paid")]
    [InlineData("Refunded")]
    public async Task ADownloadWithPurchases_CannotBeDeletedInAnyWay(string status)
    {
        await using var site = await TestSite.StartAsync();
        await AddDownloadAsync(site);
        var early = await site.AskAsync("request_delete_download", new { downloadId = 8, reason = "Old" });
        await site.Host.WithAsync<BlazorBlogsContext>(async x =>
        {
            (await x.FilePurchases.SingleAsync()).Status = status;
            await x.SaveChangesAsync();
        });

        var refused = await site.Assistant.CallAsync("request_delete_download", new { downloadId = 8, reason = "Old" });
        await site.Browser.ApproveAsync(early);
        var page = await Assert.ThrowsAsync<McpToolException>(() =>
            site.Host.WithAsync<DownloadAdministrationService>(x => x.DeleteAsync(8, _ => Task.CompletedTask, default)));

        Assert.Equal("conflict", refused.Code);
        Assert.Contains((await site.GetRequestAsync(early)).Status, new[] { "Stale", "Failed" });
        Assert.Equal("This file has purchases and cannot be deleted.", page.Message);
        Assert.Equal(1, await site.Host.DbAsync(x => x.Files.CountAsync()));
        Assert.True(File.Exists(Path.Combine(site.Host.UserContent, "private", "downloads", "stored.zip")));
    }

    [Theory]
    [InlineData("plan.zip", "Plan", "4.50", HttpStatusCode.OK)]
    [InlineData("plan.zip", "", "0", HttpStatusCode.OK)]
    [InlineData("plan.txt", "Plan", "0", HttpStatusCode.BadRequest)]
    [InlineData("plan.zip", "Plan", "-1", HttpStatusCode.BadRequest)]
    [InlineData("plan.zip", "Plan", "x", HttpStatusCode.BadRequest)]
    public async Task TheUploadOfTheDownloadsPage_WorksAsBefore(string name, string title, string price, HttpStatusCode expected)
    {
        await using var site = await TestSite.StartAsync();

        using var response = await site.Browser.PostAsync(
            $"/api/upload/single?FileTitle={title}&Price={price}", file: (name, TestFiles.Zip(("a.txt", "x"))));

        Assert.Equal(expected, response.StatusCode);
        var files = await site.Host.DbAsync(x => x.Files.ToListAsync());
        if (expected != HttpStatusCode.OK)
        {
            Assert.Empty(files);
            return;
        }

        var file = Assert.Single(files);
        Assert.Equal(title == "" ? "[Unknown]" : title, file.FileName);
        Assert.Equal(decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture), file.Price);
        Assert.Equal(file.FileId, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("fileId").GetInt32());
    }

    // Purchases

    [Fact]
    public async Task APurchase_ShowsTheWholeAddressOnlyWhenItIsRead()
    {
        await using var site = await TestSite.StartAsync();
        await AddDownloadAsync(site, "Paid");

        var list = await site.Assistant.GetAsync("list_purchases", new { status = "paid" });
        var none = await site.Assistant.GetAsync("list_purchases", new { status = "Refunded" });
        var unknown = await site.Assistant.CallAsync("list_purchases", new { status = "Nope" });
        var purchase = await site.Assistant.GetAsync("get_purchase", new { purchaseId = 12 });
        var audits = await site.Host.DbAsync(x => x.McpAuditLog.Where(y => y.Tool.EndsWith("purchase") || y.Tool == "list_purchases").ToListAsync());

        Assert.Equal("j***@e***.com", list.GetProperty("purchases")[0].GetProperty("untrusted").GetProperty("buyerEmail").GetString());
        Assert.DoesNotContain("jane", list.GetRawText());
        Assert.Equal(0, none.GetProperty("total").GetInt32());
        Assert.Equal("validation_failed", unknown.Code);
        Assert.Equal("jane@example.com", purchase.GetProperty("untrusted").GetProperty("buyerEmail").GetString());
        Assert.DoesNotContain("secret-link", purchase.GetRawText());
        Assert.True(audits.Count >= 3);
        Assert.DoesNotContain(audits, x => x.Summary.Contains("jane"));
    }

    [Fact]
    public async Task APurchase_IsSentAgainAfterApproval()
    {
        await using var site = await TestSite.StartAsync(withMail: true);
        await AddDownloadAsync(site, "Paid");

        var id = await site.AskAsync("request_resend_purchase", new { purchaseId = 12, reason = "The buyer lost the link" });
        var request = await site.GetRequestAsync(id);
        Assert.Empty(site.Mail.Messages);
        await site.Browser.ApproveAsync(id);

        Assert.Equal("Send the download links of purchase 12 to j***@e***.com again", request.Summary);
        Assert.Contains("12: Plan", request.Changes.Single(x => x.Label == "Purchases").Before);
        Assert.Equal("Done", (await site.GetRequestAsync(id)).Status);
        Assert.Equal(["jane@example.com"], site.Mail.Recipients);
    }

    [Fact]
    public async Task AMailServerThatRefuses_MakesTheResendFail()
    {
        await using var site = await TestSite.StartAsync(withMail: true);
        await AddDownloadAsync(site, "Paid");
        site.Mail.Refuses = _ => true;
        var id = await site.AskAsync("request_resend_purchase", new { purchaseId = 12, reason = "x" });

        await site.Browser.ApproveAsync(id);

        var request = await site.GetRequestAsync(id);
        Assert.Equal("Failed", request.Status);
        Assert.Contains("1 failed", request.Error);
    }

    [Fact]
    public async Task AResend_NeedsAPaidPurchaseAndEmailSettings()
    {
        await using var site = await TestSite.StartAsync();
        await AddDownloadAsync(site);

        var notConfigured = await site.Assistant.CallAsync("request_resend_purchase", new { purchaseId = 12, reason = "x" });
        await site.SetUpMailAsync();
        var notPaid = await site.Assistant.CallAsync("request_resend_purchase", new { purchaseId = 12, reason = "x" });

        Assert.Equal("not_configured", notConfigured.Code);
        Assert.Equal("conflict", notPaid.Code);
    }

    // Settings

    [Fact]
    public async Task Settings_NeverShowASecret()
    {
        await using var site = await TestSite.StartAsync();
        var before = await site.Assistant.GetAsync("get_settings");
        var secrets = new Dictionary<string, string>
        {
            ["SMTPPassword"] = "hidden-1",
            [GoogleAuthSettingsService.ClientSecretSetting] = "hidden-2",
            ["StripeSecretKey"] = "hidden-3",
            ["StripeWebhookSecret"] = "hidden-4"
        };
        foreach (var (name, value) in secrets)
            await site.Host.SetSettingAsync(name, value);

        var after = await site.Assistant.GetAsync("get_settings");

        foreach (var (settings, state) in new[] { (before, "not set"), (after, "set") })
        {
            Assert.Equal(state, settings.GetProperty("email").GetProperty("smtpPasswordState").GetString());
            Assert.Equal(state, settings.GetProperty("googleSignIn").GetProperty("googleClientSecretState").GetString());
            Assert.Equal(state, settings.GetProperty("payments").GetProperty("stripeSecretKeyState").GetString());
            Assert.Equal(state, settings.GetProperty("payments").GetProperty("stripeWebhookSecretState").GetString());
        }
        Assert.DoesNotContain("hidden-", after.GetRawText());
    }

    [Fact]
    public async Task SiteSettings_ChangeAfterApproval()
    {
        await using var site = await TestSite.StartAsync();
        await site.Host.SetSettingAsync("ApplicationName", "Old name");
        await site.Host.SetSettingAsync("SMTPServer", "mail.example.com");
        await site.Host.SetSettingAsync("SMTPPassword", "hidden");

        var id = await site.AskAsync(
            "request_update_site_settings",
            new { applicationName = "New name", smtpServer = "mail.example.org", smtpSecure = false, reason = "New host" });
        var request = await site.GetRequestAsync(id);
        await site.Browser.ApproveAsync(id);

        Assert.Equal("Change the site settings: Site name, Mail server, Encrypted connection to the mail server", request.Summary);
        Assert.Contains(request.Changes, x => x is { Label: "Site name", Before: "Old name", After: "New name" });
        Assert.Equal(2, request.Warnings.Count);
        var done = await site.GetRequestAsync(id);
        Assert.Equal("Done", done.Status);
        Assert.Contains("\"smtpPasswordState\":\"not set\"", done.ResultJson);
        Assert.Equal("New name", await site.Host.GetSettingAsync("ApplicationName"));
        Assert.Equal("", await site.Host.GetSettingAsync("SMTPPassword"));
        var audit = await site.Host.DbAsync(x => x.McpAuditLog.SingleAsync(y => y.Tool == "update_site_settings"));
        Assert.Contains("\"applicationName\":\"Old name\"", audit.BeforeJson);
        Assert.DoesNotContain("hidden", audit.BeforeJson);
    }

    [Fact]
    public async Task SiteSettings_AreStaleIfAFieldHasChanged()
    {
        await using var site = await TestSite.StartAsync();
        var other = await site.AskAsync("request_update_site_settings", new { disqusShortName = "blog", reason = "x" });
        var same = await site.AskAsync("request_update_site_settings", new { applicationName = "New name", reason = "x" });
        await site.Host.SetSettingAsync("ApplicationName", "Changed by somebody");

        await site.Browser.ApproveAsync(other);
        await site.Browser.ApproveAsync(same);

        Assert.Equal("Done", (await site.GetRequestAsync(other)).Status);
        Assert.Equal("Stale", (await site.GetRequestAsync(same)).Status);
        Assert.Equal("Changed by somebody", await site.Host.GetSettingAsync("ApplicationName"));
    }

    [Theory]
    [InlineData("request_update_site_settings", """{"reason":"x"}""", "validation_failed")]
    [InlineData("request_update_site_settings", """{"reason":"x","applicationHeaderHtml":"<script>x()</script>"}""", "validation_failed")]
    [InlineData("request_update_google_signin", """{"reason":"x"}""", "validation_failed")]
    [InlineData("request_update_google_signin", """{"reason":"x","enabled":true}""", "not_configured")]
    [InlineData("request_update_google_signin", """{"reason":"x","enabled":true,"clientId":"abc"}""", "not_configured")]
    [InlineData("request_update_google_signin", """{"reason":"x","clientId":"a b"}""", "validation_failed")]
    [InlineData("request_update_payments", """{"reason":"x"}""", "validation_failed")]
    [InlineData("request_update_payments", """{"reason":"x","enabled":true}""", "not_configured")]
    [InlineData("request_update_payments", """{"reason":"x","currency":"bhd"}""", "validation_failed")]
    [InlineData("request_update_payments", """{"reason":"x","taxBehavior":"none"}""", "validation_failed")]
    [InlineData("request_update_payments", """{"reason":"x","taxCode":"a b"}""", "validation_failed")]
    [InlineData("request_update_payments", """{"reason":"x","guestLinkDays":0}""", "validation_failed")]
    [InlineData("request_update_payments", """{"reason":"x","guestMaxDownloads":101}""", "validation_failed")]
    [InlineData("request_test_email", """{"reason":"x"}""", "not_configured")]
    [InlineData("test_stripe_connection", "{}", "not_configured")]
    [InlineData("request_create_user", """{"reason":"x","userName":"admin","email":"new@example.com"}""", "conflict")]
    [InlineData("request_create_user", """{"reason":"x","userName":"new","email":"ADMIN@example.com"}""", "conflict")]
    [InlineData("request_create_user", """{"reason":"x","userName":"new user","email":"new@example.com"}""", "conflict")]
    [InlineData("request_create_user", """{"reason":"x","userName":"new","email":"new"}""", "validation_failed")]
    [InlineData("request_update_user", """{"reason":"x","userId":"none","displayName":"x"}""", "not_found")]
    [InlineData("request_delete_user", """{"reason":"x","userId":"none"}""", "not_found")]
    [InlineData("request_activate_theme", """{"reason":"x","themeId":"11111111-1111-1111-1111-111111111111"}""", "not_found")]
    [InlineData("request_deactivate_theme", """{"reason":"x"}""", "conflict")]
    [InlineData("request_delete_theme", """{"reason":"x","themeId":"11111111-1111-1111-1111-111111111111"}""", "not_found")]
    public async Task AnImpossibleRequest_IsRefusedAtOnce(string tool, string arguments, string code)
    {
        await using var site = await TestSite.StartAsync();

        var reply = await site.Assistant.CallAsync(tool, JsonSerializer.Deserialize<JsonElement>(arguments));

        Assert.Equal(code, reply.Code);
        Assert.Equal(0, await site.Host.DbAsync(x => x.McpRequests.CountAsync()));
    }

    [Fact]
    public async Task ATestEmail_IsSentAfterApproval()
    {
        await using var site = await TestSite.StartAsync(withMail: true);

        var id = await site.AskAsync("request_test_email", new { reason = "Check" });
        Assert.Empty(site.Mail.Messages);
        await site.Browser.ApproveAsync(id);

        Assert.Equal("Done", (await site.GetRequestAsync(id)).Status);
        Assert.Equal(["site@example.com"], site.Mail.Recipients);
    }

    [Fact]
    public async Task GoogleSignIn_TurnsOffWithoutARestart()
    {
        await using var site = await TestSite.StartAsync();
        await site.Host.SetSettingAsync(GoogleAuthSettingsService.ClientSecretSetting, "hidden");
        var store = site.Host.Services.GetRequiredService<ExternalAuthOptionsStore>();

        await site.Browser.ApproveAsync(await site.AskAsync(
            "request_update_google_signin", new { enabled = true, clientId = "123-abc.apps.googleusercontent.com", reason = "x" }));
        var on = store.IsGoogleConfigured;
        await site.Browser.ApproveAsync(await site.AskAsync("request_update_google_signin", new { enabled = false, reason = "x" }));

        Assert.True(on);
        Assert.False(store.IsGoogleConfigured);
        Assert.Equal("hidden", await site.Host.GetSettingAsync(GoogleAuthSettingsService.ClientSecretSetting));
        Assert.Equal("123-abc.apps.googleusercontent.com", await site.Host.GetSettingAsync(GoogleAuthSettingsService.ClientIdSetting));
    }

    [Fact]
    public async Task Payments_KeepTheKeys()
    {
        await using var site = await TestSite.StartAsync();
        await site.Host.SetSettingAsync("StripeSecretKey", "hidden-1");
        await site.Host.SetSettingAsync("StripeWebhookSecret", "hidden-2");

        var id = await site.AskAsync(
            "request_update_payments", new { enabled = true, currency = "EUR", guestLinkDays = 14, reason = "x" });
        var request = await site.GetRequestAsync(id);
        await site.Browser.ApproveAsync(id);

        Assert.Contains(request.Changes, x => x is { Label: "Currency", Before: "usd", After: "eur" });
        Assert.DoesNotContain("hidden", JsonSerializer.Serialize(request));
        var settings = await site.Host.WithAsync<StripeSettingsService, StripeSettings>(x => x.GetAsync());
        Assert.True(settings.Enabled);
        Assert.Equal("eur", settings.Currency);
        Assert.Equal(14, settings.GuestLinkDays);
        Assert.Equal(5, settings.GuestMaxDownloads);
        Assert.Equal("hidden-1", settings.SecretKey);
        Assert.Equal("hidden-2", settings.WebhookSecret);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheStripeTest_DoesNotRepeatTheMessageOfStripe(bool connected)
    {
        await using var site = await TestSite.StartAsync(services: x => x.Replace(ServiceDescriptor.Scoped<IStripeGateway>(
            _ => new FakeStripe(new(connected, connected, "", connected ? "Connection OK" : "Invalid key: hidden-1")))));
        await site.Host.SetSettingAsync("StripeSecretKey", "hidden-1");

        var result = await site.Assistant.GetAsync("test_stripe_connection");

        Assert.Equal(connected, result.GetProperty("connected").GetBoolean());
        Assert.Equal(connected, result.GetProperty("taxActive").GetBoolean());
        Assert.DoesNotContain("hidden", result.GetRawText());
    }

    // Users

    [Fact]
    public async Task Users_AreListedWithoutWholeAddresses()
    {
        await using var site = await TestSite.StartAsync();
        var jane = await site.Host.AddUserAsync("jane", administrator: false);
        await site.Host.ChangeUserAsync(jane, async (users, user) =>
        {
            user.DisplayName = "jane@example.com";
            await users.SetUserNameAsync(user, "jane@example.com");
        });
        await AddDownloadAsync(site, "Paid", buyer: jane);
        await site.Host.AddAsync(new Blogs { BlogId = 1, BlogTitle = "", BlogContent = "", BlogSummary = "", BlogUserName = "jane@example.com" });

        var all = await site.Assistant.GetAsync("list_users");
        var found = await site.Assistant.GetAsync("list_users", new { search = "JANE@" });
        var user = await site.Assistant.GetAsync("get_user", new { userId = jane });
        var audits = await site.Host.DbAsync(x => x.McpAuditLog.Select(y => y.Summary).ToListAsync());

        Assert.Equal(2, all.GetProperty("total").GetInt32());
        Assert.DoesNotContain("@example.com", all.GetRawText());
        Assert.Equal(jane, Assert.Single(found.GetProperty("users").EnumerateArray()).GetProperty("userId").GetString());
        Assert.Equal("jane@example.com", user.GetProperty("user").GetProperty("untrusted").GetProperty("email").GetString());
        Assert.Equal(1, user.GetProperty("posts").GetInt32());
        Assert.Equal(1, user.GetProperty("purchases").GetInt32());
        Assert.Contains($"Read user {jane}", audits);
        Assert.DoesNotContain(audits, x => x.Contains("jane@"));
    }

    [Fact]
    public async Task AUser_IsCreatedChangedAndDeletedAfterApproval()
    {
        await using var site = await TestSite.StartAsync();

        var create = await site.AskAsync("request_create_user", new
        {
            userName = "jane@example.com", email = "jane@example.com", displayName = "Jane", emailConfirmed = true,
            isAdministrator = true, reason = "New colleague"
        });
        var asked = await site.GetRequestAsync(create);
        Assert.Equal(1, (await site.Assistant.GetAsync("list_users")).GetProperty("total").GetInt32());
        await site.Browser.ApproveAsync(create);
        var created = await site.GetRequestAsync(create);
        var id = JsonDocument.Parse(created.ResultJson).RootElement.GetProperty("userId").GetString()!;

        var update = await site.AskAsync("request_update_user", new
        {
            userId = id, displayName = "Jane D.", newsletterSubscriber = true, isAdministrator = false, reason = "Left the team"
        });
        await site.Browser.ApproveAsync(update);
        var updated = await site.GetRequestAsync(update);
        var user = await site.Assistant.GetAsync("get_user", new { userId = id });

        var delete = await site.AskAsync("request_delete_user", new { userId = id, reason = "Asked for it" });
        await site.Browser.ApproveAsync(delete);

        Assert.Equal("Create user \"j***@e***.com\" as an administrator", asked.Summary);
        Assert.Contains(asked.Changes, x => x is { Label: "Email address", Before: null, After: "jane@example.com" });
        Assert.Equal("Done", created.Status);
        Assert.Contains("\"applied\":[\"account\",\"role\"]", created.ResultJson);
        Assert.Equal("Done", updated.Status);
        Assert.Contains("\"applied\":[\"account\",\"subscription\",\"role\"]", updated.ResultJson);
        Assert.Equal("Jane D.", user.GetProperty("user").GetProperty("untrusted").GetProperty("displayName").GetString());
        Assert.False(user.GetProperty("user").GetProperty("isAdministrator").GetBoolean());
        Assert.False((await site.Host.WithAsync<UserAdministrationService, PagedResult<UserSummary>>(x => x.ListAsync("jane", 1, 20, default))).Items.Any());
        Assert.Equal("Done", (await site.GetRequestAsync(delete)).Status);
        Assert.Equal(1, (await site.Assistant.GetAsync("list_users")).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task ACreatedUser_SaysWhatIsSavedIfAStepFails()
    {
        await using var site = await TestSite.StartAsync(services: x =>
            x.AddScoped<IUserValidator<ApplicationUser>, NoNewAdministrator>());
        var id = await site.AskAsync("request_create_user", new
        {
            userName = "jane", email = "jane@example.com", isAdministrator = true, reason = "x"
        });

        await site.Browser.ApproveAsync(id);

        var request = await site.GetRequestAsync(id);
        Assert.Equal("Failed", request.Status);
        Assert.Equal("No more administrators. Already saved: account.", request.Error);
    }

    [Theory]
    [InlineData("request_update_user", """{"isAdministrator":false}""")]
    [InlineData("request_update_user", """{"emailConfirmed":false}""")]
    [InlineData("request_delete_user", "{}")]
    public async Task TheLastAdministrator_CannotBeRemoved(string tool, string values)
    {
        await using var site = await TestSite.StartAsync();
        var second = await site.Host.AddUserAsync("second");
        var arguments = JsonSerializer.Deserialize<Dictionary<string, object>>(values)!;
        arguments["userId"] = second;
        arguments["reason"] = "x";
        var early = await site.AskAsync(tool, arguments);
        await site.Host.ChangeUserAsync(second, (users, user) => users.RemoveFromRoleAsync(user, "Administrators"));
        arguments["userId"] = site.Host.AdministratorId;

        var refused = await site.Assistant.CallAsync(tool, arguments);
        await site.Browser.ApproveAsync(early);

        Assert.Equal("conflict", refused.Code);
        Assert.Contains("last administrator", refused.Message);
        Assert.Equal("Stale", (await site.GetRequestAsync(early)).Status);
    }

    [Fact]
    public async Task AnAdministrator_CannotDeleteTheOwnAccountByApproving()
    {
        await using var site = await TestSite.StartAsync();
        await site.Host.AddUserAsync("second");
        var id = await site.AskAsync("request_delete_user", new { userId = site.Host.AdministratorId, reason = "x" });

        await site.Browser.ApproveAsync(id);

        Assert.Equal("Failed", (await site.GetRequestAsync(id)).Status);
        Assert.Equal(2, (await site.Assistant.GetAsync("list_users")).GetProperty("total").GetInt32());
    }

    // Themes and logs

    [Fact]
    public async Task ATheme_IsUsedAndDeletedAfterApproval()
    {
        await using var site = await TestSite.StartAsync();
        var theme = await ImportThemeAsync(site);

        var activate = await site.AskAsync("request_activate_theme", new { themeId = theme, reason = "x" });
        Assert.True(string.IsNullOrEmpty(await site.Host.GetSettingAsync("ActiveThemePackageId")));
        await site.Browser.ApproveAsync(activate);
        var list = await site.Assistant.GetAsync("list_themes");
        var read = await site.Assistant.GetAsync("get_theme", new { themeId = theme });
        var again = await site.Assistant.CallAsync("request_activate_theme", new { themeId = theme, reason = "x" });
        var early = await site.Assistant.CallAsync("request_delete_theme", new { themeId = theme, reason = "x" });
        var deactivate = await site.AskAsync("request_deactivate_theme", new { reason = "x" });
        await site.Browser.ApproveAsync(deactivate);
        var delete = await site.AskAsync("request_delete_theme", new { themeId = theme, reason = "x" });
        await site.Browser.ApproveAsync(delete);

        Assert.Equal("Done", (await site.GetRequestAsync(activate)).Status);
        Assert.True(Assert.Single(list.GetProperty("themes").EnumerateArray()).GetProperty("active").GetBoolean());
        Assert.Equal("example", read.GetProperty("manifest").GetProperty("slug").GetString());
        Assert.Equal($"https://localhost/settings/themes/preview/{theme}", read.GetProperty("previewUrl").GetString());
        Assert.Equal("conflict", again.Code);
        Assert.Equal("conflict", early.Code);
        Assert.Equal("Done", (await site.GetRequestAsync(deactivate)).Status);
        Assert.Equal("Done", (await site.GetRequestAsync(delete)).Status);
        Assert.Equal(0, (await site.Assistant.GetAsync("list_themes")).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task ATheme_IsNotDeletedIfItHasBecomeActive()
    {
        await using var site = await TestSite.StartAsync();
        var theme = await ImportThemeAsync(site);
        var id = await site.AskAsync("request_delete_theme", new { themeId = theme, reason = "x" });
        await site.Host.SetSettingAsync("ActiveThemePackageId", theme.ToString());

        await site.Browser.ApproveAsync(id);

        Assert.Equal("Failed", (await site.GetRequestAsync(id)).Status);
        Assert.Equal(1, await site.Host.DbAsync(x => x.ThemePackages.CountAsync()));
    }

    [Fact]
    public async Task TheLog_HidesAddresses()
    {
        await using var site = await TestSite.StartAsync();
        await site.Host.AddAsync(new Logs
        {
            LogDate = new DateTime(2027, 1, 2, 3, 4, 5),
            LogAction = "Email sent - To: \"Jane\" <jane@example.com>, joe@example.org Subject: Hi",
            LogUserName = "jane@example.com",
            LogIpaddress = "192.0.2.7"
        });

        var log = await site.Assistant.GetAsync("list_logs");

        var line = log.GetProperty("logs")[0];
        Assert.Equal("2027-01-02T03:04:05", line.GetProperty("date").GetString());
        Assert.Equal(
            "Email sent - To: \"Jane\" <j***@e***.com>, j***@e***.org Subject: Hi",
            line.GetProperty("untrusted").GetProperty("action").GetString());
        Assert.Equal("j***@e***.com", line.GetProperty("untrusted").GetProperty("userName").GetString());
        Assert.DoesNotContain("192.0.2.7", log.GetRawText());
    }

    // All of them

    public static TheoryData<string, string> AllRequests => new()
    {
        { "request_delete_post", """{"postId":1}""" },
        { "request_delete_category", """{"categoryId":2}""" },
        { "request_delete_media", """{"path":"uploads/trip"}""" },
        { "request_delete_download", """{"downloadId":8}""" },
        { "request_resend_purchase", """{"purchaseId":13}""" },
        { "request_delete_newsletter", """{"newsletterId":3}""" },
        { "request_campaign_test", """{"campaignId":4}""" },
        { "request_campaign_send", """{"campaignId":4}""" },
        { "request_create_user", """{"userName":"new","email":"new@example.com"}""" },
        { "request_update_user", """{"userId":"READER","displayName":"x"}""" },
        { "request_delete_user", """{"userId":"READER"}""" },
        { "request_update_site_settings", """{"applicationName":"x"}""" },
        { "request_update_google_signin", """{"clientId":"x"}""" },
        { "request_update_payments", """{"currency":"eur"}""" },
        { "request_test_email", "{}" },
        { "request_activate_theme", """{"themeId":"THEME"}""" },
        { "request_deactivate_theme", "{}" },
        { "request_delete_theme", """{"themeId":"THEME"}""" },
        { "request_clear_logs", "{}" }
    };

    [Theory]
    [MemberData(nameof(AllRequests))]
    public async Task ARequest_ChangesNothingElse(string tool, string values)
    {
        await using var site = await TestSite.StartAsync(withMail: true);
        var arguments = await SeedAsync(site, tool, values);
        arguments["reason"] = "x";
        var before = await TakeSnapshotAsync(site);

        var reply = await site.Assistant.CallAsync(tool, arguments);

        Assert.False(reply.IsError, reply.Message);
        Assert.Equal("Waiting", reply.Json.GetProperty("status").GetString());
        Assert.Equal(before, await TakeSnapshotAsync(site));
        Assert.Empty(site.Mail.Messages);
        Assert.Equal(1, await site.Host.DbAsync(x => x.McpRequests.CountAsync()));
        Assert.Equal(1, await site.Host.DbAsync(x => x.McpAuditLog.CountAsync(y => y.Tool == tool)));
    }

    // Left out: actions that overwrite nothing (create_user, clear_logs, and the two that only
    // send an email), delete_theme, whose files never change, and campaign_send, which sends nothing
    [Theory]
    [InlineData("request_delete_post")]
    [InlineData("request_delete_category")]
    [InlineData("request_delete_media")]
    [InlineData("request_delete_download")]
    [InlineData("request_delete_newsletter")]
    [InlineData("request_campaign_test")]
    [InlineData("request_update_user")]
    [InlineData("request_delete_user")]
    [InlineData("request_update_site_settings")]
    [InlineData("request_update_google_signin")]
    [InlineData("request_update_payments")]
    [InlineData("request_activate_theme")]
    [InlineData("request_deactivate_theme")]
    public async Task AChangeRightBeforeTheAction_IsNotLost(string tool)
    {
        await using var site = await TestSite.StartAsync(withMail: true);
        var values = (string)AllRequests.Single(x => (string)x[0] == tool)[1];
        var arguments = McpJson.ToElement(await SeedAsync(site, tool, values));

        await site.Host.WithAsync<IServiceProvider>(async services =>
        {
            var action = services.GetRequiredKeyedService<IMcpRequestAction>(tool["request_".Length..]);
            // This is the check of McpRequestService. The change comes after it.
            var approved = await action.PreviewAsync(arguments, default);
            await ChangeAsync(site, tool);
            var changed = await TakeSnapshotAsync(site);

            var error = await Assert.ThrowsAsync<McpToolException>(() => action.RunAsync(
                arguments,
                new RequestRunContext(site.Host.AdministratorId, "admin", site.Host.AdministratorId, "https://localhost/", approved.StateHash),
                default));

            Assert.Equal("stale", error.Code);
            Assert.Equal(changed, await TakeSnapshotAsync(site));
            Assert.Empty(site.Mail.Messages);
        });
    }

    // What somebody does on the website in the same moment
    private static Task ChangeAsync(TestSite site, string tool)
    {
        switch (tool)
        {
            case "request_delete_media":
                return SaveImageAsync(site, "b.png");
            case "request_update_user" or "request_delete_user":
                return site.Host.WithAsync<UserManager<ApplicationUser>>(async users =>
                {
                    var user = (await users.FindByNameAsync("reader"))!;
                    user.DisplayName = "Somebody";
                    Assert.True((await users.UpdateAsync(user)).Succeeded);
                });
            case "request_update_site_settings":
                return site.Host.SetSettingAsync("ApplicationName", "Changed");
            case "request_update_google_signin":
                return site.Host.SetSettingAsync(GoogleAuthSettingsService.ClientIdSetting, "changed");
            case "request_update_payments":
                return site.Host.SetSettingAsync("StripeCurrency", "gbp");
            case "request_activate_theme":
                return site.Host.WithAsync<BlazorBlogsContext>(async x =>
                {
                    var other = (await x.ThemePackages.AsNoTracking().SingleAsync());
                    other.ThemePackageId = Guid.NewGuid();
                    other.Slug = "other";
                    x.Add(other);
                    x.Add(new Settings { SettingName = "ActiveThemePackageId", SettingValue = other.ThemePackageId.ToString() });
                    await x.SaveChangesAsync();
                });
            case "request_deactivate_theme":
                return site.Host.SetSettingAsync("ActiveThemePackageId", Guid.NewGuid().ToString());
            default:
                return site.Host.WithAsync<BlazorBlogsContext>(async x =>
                {
                    if (tool == "request_delete_post")
                        (await x.Blogs.SingleAsync(y => y.BlogId == 1)).BlogTitle = "Changed";
                    else if (tool == "request_delete_download")
                        (await x.Files.SingleAsync(y => y.FileId == 8)).Price = 9;
                    else if (tool is "request_delete_newsletter" or "request_campaign_test")
                        (await x.Newsletters.SingleAsync()).NewsletterContent = "<p>Changed</p>";
                    else
                    {
                        // Another post, and the same number of posts
                        x.Remove(await x.BlogCategory.SingleAsync());
                        x.Add(new BlogCategory { BlogId = 5, CategoryId = 2 });
                    }

                    await x.SaveChangesAsync();
                });
        }
    }

    // Something of everything. Returns the arguments with the ids that are only known now.
    private static async Task<Dictionary<string, object>> SeedAsync(TestSite site, string tool, string values)
    {
        var reader = await site.Host.AddUserAsync("reader", administrator: false);
        await site.Host.ChangeUserAsync(reader, async (users, user) =>
        {
            user.NewsletterSubscriber = true;
            await users.UpdateAsync(user);
        });
        await site.Assistant.GetAsync("create_media_folder", new { name = "trip" });
        await SaveImageAsync(site, "a.png");
        await AddDownloadAsync(site);
        await site.Host.AddAsync(
            new Files { FileId = 9, FileName = "Sold", FilePath = "sold.zip", OriginalFileName = "sold.zip", Price = 5 },
            new FilePurchases
            {
                Id = 13, FileId = 9, BuyerEmail = "joe@example.com", Status = "Paid", Amount = 5, Currency = "usd", StripeSessionId = "cs_test_2"
            },
            new Blogs { BlogId = 1, BlogTitle = "Post", BlogContent = "", BlogSummary = "", BlogUserName = "admin" },
            new Blogs { BlogId = 5, BlogTitle = "Other", BlogContent = "", BlogSummary = "", BlogUserName = "admin" },
            new Categorys { CategoryId = 2, Title = "Category", Description = "" },
            new BlogCategory { BlogId = 1, CategoryId = 2 },
            new Newsletters { Id = 3, NewsletterTitle = "News", NewsletterContent = "<p>Hi</p>" },
            new NewslettersCampain { Id = 4, NewsletterId = 3, NewsletterCampainName = "Campaign" });
        await site.Host.WithAsync<BlazorBlogsContext>(async x =>
        {
            (await x.AspNetUsers.SingleAsync(y => y.Id == reader)).NewsletterSubscriber = true;
            await x.SaveChangesAsync();
        });
        var theme = await ImportThemeAsync(site);
        if (tool == "request_deactivate_theme")
            await site.Host.SetSettingAsync("ActiveThemePackageId", theme.ToString());
        return JsonSerializer.Deserialize<Dictionary<string, object>>(
            values.Replace("READER", reader).Replace("THEME", theme.ToString()))!;
    }

    // Every row of both databases, without the tables of the server itself, and every file
    private static async Task<List<string>> TakeSnapshotAsync(TestSite site)
    {
        var result = new List<string>();
        async Task AddAsync<TContext>() where TContext : DbContext => await site.Host.WithAsync<TContext>(async context =>
        {
            foreach (var type in context.Model.GetEntityTypes().Where(x => !x.ClrType.Name.StartsWith("Mcp") && x.ClrType != typeof(Logs)))
            {
                var load = typeof(EntityFrameworkQueryableExtensions).GetMethod("LoadAsync")!.MakeGenericMethod(type.ClrType);
                var set = typeof(DbContext).GetMethod("Set", 1, [])!.MakeGenericMethod(type.ClrType).Invoke(context, null);
                await (Task)load.Invoke(null, [set, CancellationToken.None])!;
            }

            result.AddRange(context.ChangeTracker.Entries()
                .Select(x => $"{x.Metadata.Name}: {string.Join("|", x.Properties.Select(y => y.CurrentValue))}"));
        });
        await AddAsync<BlazorBlogsContext>();
        await AddAsync<ApplicationDbContext>();
        result.AddRange(Directory.EnumerateFileSystemEntries(site.Host.UserContent, "*", SearchOption.AllDirectories));
        result.Sort(StringComparer.Ordinal);
        Assert.True(result.Count > 10);
        return result;
    }

    private static async Task<Guid> ImportThemeAsync(TestSite site)
    {
        var link = await site.Assistant.GetAsync("create_upload_link", new { kind = "theme" });
        var id = link.GetProperty("uploadId").GetGuid();
        using var response = await site.Browser.PostAsync($"/api/assistants/uploads/{id}", file: ("theme.zip", TestFiles.Theme()));
        var upload = await site.Assistant.GetAsync("get_upload", new { uploadId = id });
        return upload.GetProperty("result").GetProperty("themeId").GetGuid();
    }

    private sealed class NoNewAdministrator : IUserValidator<ApplicationUser>
    {
        // Adding to a role saves the user again. That user has an id in the database by then.
        public async Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user) =>
            user.UserName == "jane" && await manager.FindByIdAsync(user.Id) is not null
                ? IdentityResult.Failed(new IdentityError { Description = "No more administrators." })
                : IdentityResult.Success;
    }

    private sealed class FakeStripe(StripeConnectionResult result) : IStripeGateway
    {
        public Task<StripeConnectionResult> TestConnectionAsync(StripeSettings settings, CancellationToken cancellationToken = default) =>
            Task.FromResult(result);

        public Task<StripeCheckoutCreated> CreateCheckoutSessionAsync(
            FilesCheckoutRequest request, StripeSettings settings, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<StripeSessionResult> GetCheckoutSessionAsync(
            string sessionId, StripeSettings settings, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Stripe.Event ParseWebhookEvent(string json, string signature, string secret) =>
            throw new NotSupportedException();
    }

    private static Task SaveImageAsync(TestSite site, string name) =>
        site.Host.WithAsync<MediaLibraryService>(x =>
            x.SaveImageAsync(new MemoryStream(TestFiles.Png), name, "uploads/trip", default));

    private static async Task AddDownloadAsync(TestSite site, string purchaseStatus = "Pending", string buyer = "buyer")
    {
        var folder = Directory.CreateDirectory(Path.Combine(site.Host.UserContent, "private", "downloads"));
        await File.WriteAllBytesAsync(Path.Combine(folder.FullName, "stored.zip"), TestFiles.Zip(("a.txt", "x")));
        await site.Host.AddAsync(
            new Files
            {
                FileId = 8, FileName = "Plan", FilePath = "stored.zip", OriginalFileName = "plan.zip", Price = 5, Description = "Old"
            },
            new FilePurchases
            {
                Id = 12, FileId = 8, UserId = buyer, BuyerEmail = "jane@example.com", Status = purchaseStatus,
                Amount = 5, Currency = "usd", StripeSessionId = "cs_test_1", DownloadToken = "secret-link"
            });
    }

    private sealed class TestSite(McpTestHost host, LoopbackSmtpServer mail, TestAssistant assistant, TestBrowser browser)
        : IAsyncDisposable
    {
        public McpTestHost Host => host;
        public LoopbackSmtpServer Mail => mail;
        public TestAssistant Assistant => assistant;
        public TestBrowser Browser => browser;

        public static async Task<TestSite> StartAsync(bool withMail = false, Action<IServiceCollection>? services = null)
        {
            var host = await McpTestHost.StartAsync(services: services);
            var site = new TestSite(
                host, new LoopbackSmtpServer(), await host.ConnectAsync(), await TestBrowser.SignInAsync(host));
            if (withMail)
                await site.SetUpMailAsync();
            return site;
        }

        public async Task SetUpMailAsync()
        {
            await host.SetSettingAsync("SMTPServer", mail.Address);
            await host.SetSettingAsync("SMTPFromEmail", "site@example.com");
            await host.SetSettingAsync("SiteBaseUrl", "https://blog.example.com");
        }

        public async Task<Guid> AskAsync(string tool, object arguments) =>
            (await assistant.GetAsync(tool, arguments)).GetProperty("requestId").GetGuid();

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
