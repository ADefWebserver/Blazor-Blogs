using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;

namespace BlazorBlogs.Mcp;

/// <summary>The registered tools and their kinds.</summary>
public sealed class McpToolCatalog(IOptions<McpServerOptions> options)
{
    private readonly Dictionary<string, McpServerTool> _tools =
        (options.Value.ToolCollection ?? []).ToDictionary(x => x.ProtocolTool.Name, StringComparer.Ordinal);

    public IReadOnlyCollection<McpServerTool> Tools => _tools.Values;

    /// <returns>Null for an unknown tool.</returns>
    public McpServerTool Find(string name) => name is null ? null : _tools.GetValueOrDefault(name);

    public static McpToolInfoAttribute GetInfo(McpServerTool tool) =>
        tool.Metadata.OfType<McpToolInfoAttribute>().LastOrDefault();

    /// <summary>A tool without these would skip the checks of <see cref="McpToolFilter"/>.</summary>
    /// <returns>What is wrong. Empty if everything is fine.</returns>
    public static IReadOnlyList<string> FindProblems(IEnumerable<McpServerTool> tools)
    {
        var problems = new List<string>();
        foreach (var tool in tools)
        {
            var name = tool.ProtocolTool.Name;
            void Require(bool condition, string what)
            {
                if (!condition)
                    problems.Add($"Tool {name}: {what}");
            }

            Require(!string.IsNullOrWhiteSpace(tool.ProtocolTool.Title), "the title is missing.");
            Require(!string.IsNullOrWhiteSpace(tool.ProtocolTool.Description), "the description is missing.");

            var info = GetInfo(tool);
            Require(info is not null, $"[{nameof(McpToolInfoAttribute)}] is missing.");
            if (info is null)
                continue;

            string[] starts = info.Kind switch
            {
                McpToolKind.Read => ["get_", "list_", "test_"],
                McpToolKind.Write => ["create_", "update_", "cancel_", "send_"],
                _ => ["request_"]
            };
            Require(starts.Any(x => name.StartsWith(x, StringComparison.Ordinal)), $"the name does not fit the kind {info.Kind}.");

            var annotations = tool.ProtocolTool.Annotations;
            Require(annotations?.ReadOnlyHint == (info.Kind == McpToolKind.Read), "ReadOnly does not fit the kind.");
            // An update overwrites. Everything else that deletes waits for approval.
            Require(
                info.Kind == McpToolKind.Read
                    || annotations?.DestructiveHint == name.StartsWith("update_", StringComparison.Ordinal),
                "Destructive does not fit the name.");
        }

        return problems;
    }
}
