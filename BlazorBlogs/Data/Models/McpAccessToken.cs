namespace BlazorBlogs.Data.Models;

/// <summary>An access token of an administrator. Only the hash of the token is stored.</summary>
public sealed class McpAccessToken
{
    public Guid TokenId { get; set; }
    public string UserId { get; set; } = "";
    public string Name { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public string Prefix { get; set; } = "";
    public string Access { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? LastUsedUtc { get; set; }
    public DateTime? RevokedUtc { get; set; }
}
