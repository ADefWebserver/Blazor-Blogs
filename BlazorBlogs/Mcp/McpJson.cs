using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace BlazorBlogs.Mcp;

/// <summary>JSON and fingerprints of tool arguments, results and stored previews.</summary>
public static class McpJson
{
    /// <remarks>
    /// The default encoder turns every "&lt;" into six characters. The text is JSON inside
    /// JSON and is never written into a page, so the relaxed encoder is safe here.
    /// </remarks>
    public static readonly JsonSerializerOptions Options = CreateOptions();

    public static string Serialize(object value) => JsonSerializer.Serialize(value, Options);

    public static T Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);

    public static JsonElement ToElement(object value) => JsonSerializer.SerializeToElement(value, Options);

    public static string Hash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>The same values in another order of names give the same hash.</summary>
    public static string Hash(JsonElement value) => Hash(Sort(JsonSerializer.SerializeToNode(value))?.ToJsonString() ?? "null");

    private static JsonNode Sort(JsonNode node) => node switch
    {
        JsonObject item => new JsonObject(item
            .Where(x => x.Value is not null)
            .OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => KeyValuePair.Create(x.Key, Sort(x.Value)))),
        JsonArray list => new JsonArray(list.Select(Sort).ToArray()),
        null => null,
        _ => node.DeepClone()
    };

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver()
        };
        options.MakeReadOnly();
        return options;
    }
}
