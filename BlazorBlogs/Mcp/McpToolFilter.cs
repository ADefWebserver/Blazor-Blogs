using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlazorBlogs.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BlazorBlogs.Mcp;

/// <summary>Runs around every tool: rights, limits, repeated calls, error codes and audit.</summary>
public sealed class McpToolFilter(
    McpToolCatalog catalog,
    McpCallerAccessor callers,
    McpRateLimits limits,
    McpRecentCalls recentCalls,
    McpAuditService audit,
    McpAuditDetails details,
    IOptionsMonitor<McpOptions> options,
    ILogger<McpToolFilter> logger)
{
    private sealed record Error(string Code, string Message, object Details = null);

    public static McpRequestHandler<CallToolRequestParams, CallToolResult> WrapCall(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        (context, ct) => context.Services.GetRequiredService<McpToolFilter>().CallAsync(context, next, ct);

    /// <summary>A read-only token does not see the tools that it cannot use.</summary>
    public static McpRequestHandler<ListToolsRequestParams, ListToolsResult> WrapList(
        McpRequestHandler<ListToolsRequestParams, ListToolsResult> next) =>
        async (context, ct) =>
        {
            var result = await next(context, ct);
            var caller = await context.Services.GetRequiredService<McpCallerAccessor>().GetAsync();
            if (caller.Access == McpAccess.ReadOnly)
            {
                var catalog = context.Services.GetRequiredService<McpToolCatalog>();
                result.Tools = result.Tools
                    .Where(x => catalog.Find(x.Name) is McpServerTool tool
                        && McpToolCatalog.GetInfo(tool)?.Kind == McpToolKind.Read)
                    .ToList();
            }

            return result;
        };

    private async ValueTask<CallToolResult> CallAsync(
        RequestContext<CallToolRequestParams> context,
        McpRequestHandler<CallToolRequestParams, CallToolResult> next,
        CancellationToken ct)
    {
        // The SDK answers a call to an unknown tool
        if (catalog.Find(context.Params?.Name) is not McpServerTool tool)
            return await next(context, ct);

        var name = tool.ProtocolTool.Name;
        var info = McpToolCatalog.GetInfo(tool);

        McpCaller caller;
        try
        {
            caller = await callers.GetAsync();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return ToResult(Map(ex, name));
        }

        if (info.Kind != McpToolKind.Read)
        {
            if (caller.Access != McpAccess.Full)
                return ToResult(new Error(
                    McpErrors.Forbidden,
                    "This access token can only read. An administrator can create a token with full access on the Assistants page."));

            if (limits.TakeWrite(caller.TokenId, options.CurrentValue.WritesPerMinute) is int seconds)
                return ToResult(new Error(
                    McpErrors.RateLimited,
                    $"Too many changes in one minute. Try again in {seconds} seconds.",
                    new { retryAfterSeconds = seconds }));
        }

        Task<CallToolResult> Run() => RunAsync(context, next, tool, info, caller, ct);

        if (!name.StartsWith("create_", StringComparison.Ordinal))
            return await Run();

        // The same call again returns the first result. It changes nothing, so it is not audited.
        var key = $"{caller.TokenId}:{name}:{McpJson.Hash(McpJson.ToElement(context.Params.Arguments))}";
        var (result, repeated) = await recentCalls.RunAsync(key, Run, x => x.IsError != true, ct);
        return repeated ? MarkRepeated(result) : result;
    }

    private async Task<CallToolResult> RunAsync(
        RequestContext<CallToolRequestParams> context,
        McpRequestHandler<CallToolRequestParams, CallToolResult> next,
        McpServerTool tool,
        McpToolInfoAttribute info,
        McpCaller caller,
        CancellationToken ct)
    {
        var name = tool.ProtocolTool.Name;
        var started = Stopwatch.GetTimestamp();
        // Stays like this if the client disconnects, because then nobody knows the result
        var outcome = McpAuditService.Started;
        try
        {
            CheckArgumentNames(tool, context.Params.Arguments);
            var result = await next(context, ct);

            var length = result.Content.OfType<TextContentBlock>().Sum(x => x.Text.Length);
            if (length > options.CurrentValue.MaxResultChars)
            {
                logger.LogError("The result of {Tool} has {Length} characters, which is too long.", name, length);
                outcome = McpErrors.ResultTooLarge;
                return ToResult(new Error(outcome, "The result is too long. Ask for a smaller part."));
            }

            outcome = result.IsError == true ? McpErrors.InternalError : McpAuditService.Ok;
            return result;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            var error = Map(ex, name);
            outcome = error.Code;
            return ToResult(error);
        }
        finally
        {
            if (info.Kind != McpToolKind.Read || info.PersonalData)
            {
                await audit.FinishAsync(
                    McpAuditSubject.From(caller),
                    name,
                    details,
                    outcome,
                    isChange: info.Kind == McpToolKind.Write,
                    (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }
    }

    // The SDK ignores an argument it does not know. A misspelled name would then look like
    // a change that worked.
    private static void CheckArgumentNames(McpServerTool tool, IDictionary<string, JsonElement> arguments)
    {
        if (arguments is null)
            return;

        var known = tool.ProtocolTool.InputSchema.TryGetProperty("properties", out var properties)
            ? properties.EnumerateObject().Select(x => x.Name).ToHashSet(StringComparer.Ordinal)
            : [];
        var unknown = arguments.Keys.Where(x => !known.Contains(x)).ToList();
        if (unknown.Count > 0)
            throw new McpToolException(
                McpErrors.ValidationFailed,
                $"Unknown argument: {string.Join(", ", unknown)}.",
                new { fields = unknown, allowed = known });
    }

    private Error Map(Exception exception, string tool)
    {
        switch (exception)
        {
            case McpToolException ex:
                return new Error(ex.Code, ex.Message, ex.Details);
            case KeyNotFoundException ex:
                return new Error(McpErrors.NotFound, ex.Message);
            case ThemePackageValidationException or ThemePackageTooLargeException:
                return new Error(McpErrors.ValidationFailed, exception.Message);
            case ThemePackageConflictException:
                return new Error(McpErrors.Conflict, exception.Message);
            case ArgumentException or JsonException:
                logger.LogInformation(exception, "Wrong arguments for {Tool}.", tool);
                return new Error(McpErrors.ValidationFailed, WithoutParameterName(exception.Message));
            case DbException or DbUpdateException or RetryLimitExceededException
                or IOException or UnauthorizedAccessException or TimeoutException:
                logger.LogError(exception, "{Tool} could not reach the database or a file.", tool);
                return new Error(McpErrors.Unavailable, "The database or a file of this site is not available. Try again later.");
            default:
                logger.LogError(exception, "{Tool} failed.", tool);
                return new Error(McpErrors.InternalError, "The tool failed. Details are in the log of the server.");
        }
    }

    private static string WithoutParameterName(string message)
    {
        var index = message.IndexOf(" (Parameter '", StringComparison.Ordinal);
        return index < 0 ? message : message[..index];
    }

    private static CallToolResult ToResult(Error error) => new()
    {
        IsError = true,
        Content = [new TextContentBlock
        {
            Text = McpJson.Serialize(new { code = error.Code, message = error.Message, details = error.Details })
        }]
    };

    private static CallToolResult MarkRepeated(CallToolResult first)
    {
        if (first.Content is not [TextContentBlock text] || JsonNode.Parse(text.Text) is not JsonObject json)
            return first;

        json["repeated"] = true;
        return new CallToolResult { Content = [new TextContentBlock { Text = json.ToJsonString(McpJson.Options) }] };
    }
}
