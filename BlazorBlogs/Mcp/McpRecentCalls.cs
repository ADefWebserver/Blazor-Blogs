namespace BlazorBlogs.Mcp;

/// <summary>
/// Remembers successful calls for ten minutes. Assistants repeat a call after a timeout,
/// and a second post would be public at once.
/// </summary>
public sealed class McpRecentCalls(TimeProvider time)
{
    private static readonly TimeSpan Memory = TimeSpan.FromMinutes(10);

    private sealed class Call
    {
        public DateTimeOffset Started { get; init; }
        public TaskCompletionSource<object> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Call> _calls = [];

    /// <summary>
    /// Runs the call, or returns the result of the same call that runs or ran before. A
    /// call that failed is forgotten, so that it can be tried again.
    /// </summary>
    public async Task<(T Result, bool Repeated)> RunAsync<T>(
        string key,
        Func<Task<T>> run,
        Func<T, bool> succeeded,
        CancellationToken ct) where T : class
    {
        while (true)
        {
            Call call;
            var isFirst = false;
            lock (_lock)
            {
                var now = time.GetUtcNow();
                foreach (var old in _calls
                    .Where(x => now - x.Value.Started >= Memory && x.Value.Result.Task.IsCompleted)
                    .Select(x => x.Key)
                    .ToList())
                    _calls.Remove(old);

                if (!_calls.TryGetValue(key, out call))
                {
                    _calls[key] = call = new Call { Started = now };
                    isFirst = true;
                }
            }

            if (!isFirst)
            {
                if (await call.Result.Task.WaitAsync(ct) is T earlier)
                    return (earlier, true);
                continue;
            }

            T result = null;
            try
            {
                result = await run();
                return (result, false);
            }
            finally
            {
                if (result is not null && succeeded(result))
                {
                    call.Result.SetResult(result);
                }
                else
                {
                    lock (_lock)
                        _calls.Remove(key);
                    call.Result.SetResult(null);
                }
            }
        }
    }
}
