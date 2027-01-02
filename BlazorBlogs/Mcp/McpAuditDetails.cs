namespace BlazorBlogs.Mcp;

/// <summary>What a tool or an action says about its change. One instance for each call.</summary>
public sealed class McpAuditDetails
{
    public string TargetId { get; set; }

    /// <summary>No addresses or other personal data: use ids.</summary>
    public string Summary { get; set; }

    /// <summary>The old content, for a tool that overwrites it.</summary>
    public object Before { get; set; }

    /// <summary>Set by <see cref="McpAuditService.SaveBeforeAsync"/>.</summary>
    public long? StartedAuditId { get; set; }
}

/// <param name="ReferenceId">The request or the upload.</param>
public sealed record McpAuditSubject(
    Guid? TokenId,
    string TokenName,
    string UserName,
    string IpAddress,
    Guid? ReferenceId)
{
    public static McpAuditSubject From(McpCaller caller) =>
        new(caller.TokenId, caller.TokenName, caller.UserName, caller.IpAddress, null);
}
