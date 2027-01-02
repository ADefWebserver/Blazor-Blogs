using System.Text.Json;

namespace BlazorBlogs.Mcp.Requests;

/// <summary>One row of "before and after". Shown as plain text.</summary>
public sealed record RequestChange(string Label, string Before, string After);

/// <summary>What the approver sees. It comes from the data of the site, never from the assistant.</summary>
/// <param name="Summary">One line, without full addresses: lists show it too.</param>
/// <param name="StateHash">The fingerprint of the state that the preview is based on.</param>
public sealed record RequestPreview(
    string Summary,
    string TargetId,
    IReadOnlyList<RequestChange> Changes,
    IReadOnlyList<string> Warnings,
    string StateHash)
{
    public static string HashOf(params object[] state) => McpJson.Hash(McpJson.Serialize(state));

    /// <summary>For an action that does not depend on a state.</summary>
    public static readonly string NoState = McpJson.Hash("");
}

/// <param name="KeepApproved">Only for sending a campaign: the approval is used in several calls.</param>
public sealed record RequestOutcome(object Result, bool KeepApproved = false);

/// <param name="StateHash">The fingerprint of the state that was approved.</param>
public sealed record RequestRunContext(
    string ApproverUserId,
    string ApproverUserName,
    string RequestedByUserId,
    string BaseUrl,
    string StateHash)
{
    /// <summary>
    /// Throws if the state is not the approved one. An action that overwrites or deletes
    /// something calls this in the step that saves the change. Nobody can then change
    /// anything between the check and the change.
    /// </summary>
    public void CheckState(string stateHash)
    {
        if (stateHash != StateHash)
            throw new McpToolException(
                McpErrors.Stale,
                "Something has changed since the assistant asked, so nothing was done. Ask for the change again.");
    }
}

/// <summary>A change that runs after an administrator has approved it on the website.</summary>
public interface IMcpRequestAction
{
    /// <summary>Checks the arguments and describes the change. Changes nothing.</summary>
    Task<RequestPreview> PreviewAsync(JsonElement arguments, CancellationToken ct);

    Task<RequestOutcome> RunAsync(JsonElement arguments, RequestRunContext context, CancellationToken ct);
}

public abstract class McpRequestAction<TArguments> : IMcpRequestAction
{
    protected abstract Task<RequestPreview> PreviewAsync(TArguments arguments, CancellationToken ct);

    protected abstract Task<RequestOutcome> RunAsync(TArguments arguments, RequestRunContext context, CancellationToken ct);

    Task<RequestPreview> IMcpRequestAction.PreviewAsync(JsonElement arguments, CancellationToken ct) =>
        PreviewAsync(Read(arguments), ct);

    Task<RequestOutcome> IMcpRequestAction.RunAsync(JsonElement arguments, RequestRunContext context, CancellationToken ct) =>
        RunAsync(Read(arguments), context, ct);

    private static TArguments Read(JsonElement arguments) => arguments.Deserialize<TArguments>(McpJson.Options);
}
