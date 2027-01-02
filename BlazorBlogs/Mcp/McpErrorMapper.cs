using System.Data.Common;
using System.Text.Json;
using BlazorBlogs.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace BlazorBlogs.Mcp;

/// <summary>An error as the assistant and the website show it.</summary>
public sealed record McpError(string Code, string Message, object Details = null);

/// <summary>Turns exceptions into errors. What nobody expected is only described in the server log.</summary>
public static class McpErrorMapper
{
    /// <param name="what">The tool or the action, for the log.</param>
    public static McpError Map(Exception exception, string what, ILogger logger)
    {
        switch (exception)
        {
            case McpToolException ex:
                return new McpError(ex.Code, ex.Message, ex.Details);
            case KeyNotFoundException ex:
                return new McpError(McpErrors.NotFound, ex.Message);
            case ThemePackageValidationException or ThemePackageTooLargeException:
                return new McpError(McpErrors.ValidationFailed, exception.Message);
            case ThemePackageConflictException:
                return new McpError(McpErrors.Conflict, exception.Message);
            case ArgumentException or JsonException:
                logger.LogInformation(exception, "Wrong arguments for {Tool}.", what);
                return new McpError(McpErrors.ValidationFailed, WithoutParameterName(exception.Message));
            case DbException or DbUpdateException or RetryLimitExceededException
                or IOException or UnauthorizedAccessException or TimeoutException:
                logger.LogError(exception, "{Tool} could not reach the database or a file.", what);
                return new McpError(McpErrors.Unavailable, "The database or a file of this site is not available. Try again later.");
            default:
                logger.LogError(exception, "{Tool} failed.", what);
                return new McpError(McpErrors.InternalError, "This failed. Details are in the log of the server.");
        }
    }

    private static string WithoutParameterName(string message)
    {
        var index = message.IndexOf(" (Parameter '", StringComparison.Ordinal);
        return index < 0 ? message : message[..index];
    }
}
