using System.Net.Mail;
using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using BlazorBlogs.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BlazorBlogs.Tests;

public sealed class EmailServiceTests
{
    private const string Reader = "reader@example.com";

    [Fact]
    public async Task ACompleteEmail_IsSentAndLogged()
    {
        await using var server = new LoopbackSmtpServer();
        await using var site = await TestSite.CreateAsync(server.Address);

        var result = await site.SendAsync();

        Assert.Equal("", result);
        var message = Assert.Single(server.Messages);
        Assert.Contains("Subject: Hello", message);
        Assert.Contains("The text", message);
        Assert.StartsWith("Email-Sent", Assert.Single(await site.LogActionsAsync()));
    }

    [Theory]
    [InlineData("First line\nSecond line", "", "", "<p>The text</p>")]
    [InlineData("First line\r\nBcc: other@example.com", "", "", "<p>The text</p>")]
    [InlineData(null, "", "", "<p>The text</p>")]
    [InlineData("Hello", "not an address", "", "<p>The text</p>")]
    [InlineData("Hello", "", "not an address", "<p>The text</p>")]
    [InlineData("Hello", "", "", null)]
    public async Task AnEmailThatCannotBeBuilt_IsNotSentAndReturnsTheError(
        string? subject, string cc, string replyTo, string? body)
    {
        await using var server = new LoopbackSmtpServer();
        await using var site = await TestSite.CreateAsync(server.Address);

        var result = await site.SendAsync(subject, cc, replyTo, body);

        Assert.StartsWith($"{Reader}: ", result);
        Assert.Empty(server.Messages);
        Assert.Equal([$"Email-Error - Error: {result}"], await site.LogActionsAsync());
    }

    [Fact]
    public async Task ANewsletterWithALineBreakInItsTitle_IsNotSent()
    {
        await using var server = new LoopbackSmtpServer();
        await using var site = await TestSite.CreateAsync(server.Address);
        using var html = AlternateView.CreateAlternateViewFromString("<p>The text</p>", null, "text/html");

        var result = await site.Service.SendMailAlternateViewAsync(
            false, Reader, Reader, "", "", "", "First line\nSecond line", "The text", html,
            new Dictionary<string, string> { ["List-Unsubscribe"] = "<https://example.com/u>" });

        Assert.StartsWith($"{Reader}: ", result);
        Assert.Empty(server.Messages);
    }

    [Fact]
    public async Task AFailedEmail_DoesNotStopTheNextOne()
    {
        await using var server = new LoopbackSmtpServer();
        await using var site = await TestSite.CreateAsync(server.Address);

        Assert.NotEqual("", await site.SendAsync(subject: "First line\nSecond line"));
        Assert.Equal("", await site.SendAsync(subject: "Second email"));

        Assert.Contains("Subject: Second email", Assert.Single(server.Messages));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-25")]
    [InlineData("65536")]
    [InlineData("99999999999")]
    public async Task AWrongPort_ReturnsAndLogsAnError(string port)
    {
        await using var site = await TestSite.CreateAsync($"127.0.0.1:{port}");

        var result = await site.SendAsync();

        Assert.Equal(
            $"Cannot send email - the port \"{port}\" in the SMTP server setting is not a number from 1 to 65535",
            result);
        Assert.Equal([$"Email-Error - Error: {result}"], await site.LogActionsAsync());
    }

    [Fact]
    public async Task TheError_IsReturnedEvenWhenItCannotBeLogged()
    {
        await using var server = new LoopbackSmtpServer();
        await using var site = await TestSite.CreateAsync(server.Address, failLogs: true);

        var result = await site.SendAsync(subject: "First line\nSecond line");

        Assert.StartsWith($"{Reader}: ", result);
        Assert.Empty(server.Messages);
        // Nothing may stay behind that breaks the next save on the same context.
        Assert.False(site.Context.ChangeTracker.HasChanges());
    }

    private sealed class TestSite : IAsyncDisposable
    {
        public BlazorBlogsContext Context { get; }
        public EmailService Service { get; }

        private TestSite(BlazorBlogsContext context)
        {
            Context = context;
            Service = new EmailService(
                context,
                new GeneralSettingsService(context),
                NullLogger<EmailService>.Instance);
        }

        public static async Task<TestSite> CreateAsync(string smtpServer, bool failLogs = false)
        {
            var options = new DbContextOptionsBuilder<BlazorBlogsContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                .Options;
            var context = failLogs ? new FailingLogContext(options) : new BlazorBlogsContext(options);
            var settings = new GeneralSettingsService(context);
            await settings.SetSettingAsync("SMTPServer", smtpServer);
            await settings.SetSettingAsync("SMTPFromEmail", "site@example.com");
            return new TestSite(context);
        }

        public Task<string> SendAsync(
            string? subject = "Hello", string cc = "", string replyTo = "", string? body = "<p>The text</p>") =>
            Service.SendMailAsync(false, Reader, Reader, cc, "", replyTo, subject, body);

        public Task<string[]> LogActionsAsync() =>
            Context.Logs.AsNoTracking().Select(x => x.LogAction).ToArrayAsync();

        public ValueTask DisposeAsync() => Context.DisposeAsync();
    }

    private sealed class FailingLogContext(DbContextOptions<BlazorBlogsContext> options)
        : BlazorBlogsContext(options)
    {
        public override int SaveChanges() =>
            ChangeTracker.Entries<Logs>().Any(x => x.State == EntityState.Added)
                ? throw new InvalidOperationException("Simulated database failure.")
                : base.SaveChanges();
    }
}
