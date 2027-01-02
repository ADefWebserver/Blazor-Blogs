using System.ComponentModel;
using BlazorBlogs.Mcp;
using BlazorBlogs.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;

namespace BlazorBlogs.Tests;

public sealed class McpToolCatalogTests
{
    private static readonly string[] ReadTools =
    [
        "get_site_status", "list_requests", "get_request",
        "list_posts", "get_post",
        "list_categories",
        "list_newsletters", "get_newsletter",
        "list_campaigns", "get_campaign",
        "list_media", "get_upload",
        "list_downloads", "get_download",
        "list_purchases", "get_purchase",
        "get_settings", "test_stripe_connection",
        "list_users", "get_user",
        "list_themes", "get_theme", "list_logs"
    ];

    private static readonly string[] OtherTools =
    [
        "cancel_request",
        "create_post", "update_post", "request_delete_post",
        "create_category", "update_category", "request_delete_category",
        "create_newsletter", "update_newsletter", "request_delete_newsletter",
        "create_campaign", "request_campaign_test", "request_campaign_send", "send_campaign_batch",
        "create_media_folder", "request_delete_media", "create_upload_link",
        "update_download", "request_delete_download",
        "request_resend_purchase",
        "request_update_site_settings", "request_test_email",
        "request_update_google_signin", "request_update_payments",
        "request_create_user", "request_update_user", "request_delete_user",
        "request_activate_theme", "request_deactivate_theme", "request_delete_theme",
        "request_clear_logs"
    ];

    [Fact]
    public async Task TheListOfTools_IsTheExpectedOne()
    {
        await using var host = await McpTestHost.StartAsync();
        await using var assistant = await host.ConnectAsync();
        await using var reader = await host.ConnectAsync(McpAccess.ReadOnly);

        Assert.Equal(54, ReadTools.Length + OtherTools.Length);
        Assert.Equal(ReadTools.Concat(OtherTools).Order(), (await assistant.ListToolNamesAsync()).Order());
        Assert.Equal(ReadTools.Order(), (await reader.ListToolNamesAsync()).Order());
    }

    [Fact]
    public async Task EveryTool_HasWhatTheFilterAndTheAssistantNeed()
    {
        await using var host = await McpTestHost.StartAsync();
        var tools = host.Services.GetRequiredService<McpToolCatalog>().Tools;

        Assert.Empty(McpToolCatalog.FindProblems(tools));
        foreach (var tool in tools)
        {
            foreach (var argument in GetArguments(tool))
            {
                Assert.True(
                    argument.Value.TryGetProperty("description", out var text) && !string.IsNullOrWhiteSpace(text.GetString()),
                    $"{tool.ProtocolTool.Name}: {argument.Name} has no description.");
            }
        }
    }

    [Fact]
    public async Task NoArgument_IsNamedLikeASecret()
    {
        await using var host = await McpTestHost.StartAsync();

        foreach (var tool in host.Services.GetRequiredService<McpToolCatalog>().Tools)
        {
            foreach (var argument in GetArguments(tool))
                Assert.DoesNotMatch("(?i)password|secret|apikey|token", argument.Name);
        }
    }

    [Theory]
    [InlineData(nameof(BadTools.NoInfo), "McpToolInfoAttribute")]
    [InlineData(nameof(BadTools.NoTitle), "title")]
    [InlineData(nameof(BadTools.WrongName), "name does not fit")]
    [InlineData(nameof(BadTools.WrongReadOnly), "ReadOnly")]
    [InlineData(nameof(BadTools.WrongDestructive), "Destructive")]
    public void Startup_FindsAToolThatIsNotComplete(string method, string problem)
    {
        var tool = McpServerTool.Create(typeof(BadTools).GetMethod(method)!);

        Assert.Contains(McpToolCatalog.FindProblems([tool]), x => x.Contains(problem));
    }

    [Fact]
    public void Startup_RefusesAToolThatIsNotComplete()
    {
        using var host = new McpTestHost(services: services => services.AddMcpServer().WithTools(
            [McpServerTool.Create(typeof(BadTools).GetMethod(nameof(BadTools.NoInfo))!)]));

        var error = Assert.ThrowsAny<Exception>(() => host.Services);

        Assert.Contains("get_bad", error.ToString());
    }

    private static IEnumerable<System.Text.Json.JsonProperty> GetArguments(McpServerTool tool) =>
        tool.ProtocolTool.InputSchema.TryGetProperty("properties", out var properties)
            ? properties.EnumerateObject()
            : [];

    private static class BadTools
    {
        [McpServerTool(Name = "get_bad", Title = "Bad", ReadOnly = true), Description("x")]
        public static string NoInfo() => "";

        [McpServerTool(Name = "get_bad", ReadOnly = true), McpToolInfo(McpToolKind.Read), Description("x")]
        public static string NoTitle() => "";

        [McpServerTool(Name = "delete_bad", Title = "Bad", ReadOnly = false, Destructive = false), McpToolInfo(McpToolKind.Write), Description("x")]
        public static string WrongName() => "";

        [McpServerTool(Name = "create_bad", Title = "Bad", ReadOnly = true), McpToolInfo(McpToolKind.Write), Description("x")]
        public static string WrongReadOnly() => "";

        [McpServerTool(Name = "update_bad", Title = "Bad", ReadOnly = false, Destructive = false), McpToolInfo(McpToolKind.Write), Description("x")]
        public static string WrongDestructive() => "";
    }
}
