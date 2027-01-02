namespace BlazorBlogs.Mcp;

/// <summary>Counts the calls of each token, in windows of one minute, in memory.</summary>
public sealed class McpRateLimits(TimeProvider time)
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Lock _lock = new();
    private readonly Dictionary<(Guid TokenId, string Kind), (DateTimeOffset Start, int Count)> _windows = [];

    /// <returns>Null if the call is allowed, otherwise the seconds to wait.</returns>
    public int? TakeRequest(Guid tokenId, int perMinute) => Take((tokenId, "request"), perMinute);

    /// <returns>Null if the change is allowed, otherwise the seconds to wait.</returns>
    public int? TakeWrite(Guid tokenId, int perMinute) => Take((tokenId, "write"), perMinute);

    private int? Take((Guid, string) key, int perMinute)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            if (!_windows.TryGetValue(key, out var window) || now - window.Start >= Window)
            {
                // Tokens that are no longer used must not stay in memory
                foreach (var old in _windows.Where(x => now - x.Value.Start >= Window).Select(x => x.Key).ToList())
                    _windows.Remove(old);
                window = (now, 0);
            }

            if (window.Count >= perMinute)
                return Math.Max(1, (int)Math.Ceiling((window.Start + Window - now).TotalSeconds));

            _windows[key] = (window.Start, window.Count + 1);
            return null;
        }
    }
}
