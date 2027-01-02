namespace BlazorBlogs.Mcp;

public enum McpToolKind
{
    /// <summary>Changes nothing.</summary>
    Read,
    /// <summary>Changes something at once.</summary>
    Write,
    /// <summary>Only creates a request. The change runs after approval on the website.</summary>
    Ask
}

/// <summary>Every tool method needs this attribute. The app does not start without it.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class McpToolInfoAttribute(McpToolKind kind) : Attribute
{
    public McpToolKind Kind { get; } = kind;

    /// <summary>The call is audited even if it only reads.</summary>
    public bool PersonalData { get; init; }
}
