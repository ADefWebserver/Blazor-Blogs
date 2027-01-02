namespace BlazorBlogs;

/// <summary>
/// One lock for each record, for example "post:42". Checking the version of a record and
/// saving it must happen together: otherwise two calls at the same time both pass the check.
/// </summary>
public sealed class RecordLocks
{
    private sealed class Entry
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int Users;
    }

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Entry> _entries = [];

    public async Task<T> RunAsync<T>(string key, Func<Task<T>> action, CancellationToken ct)
    {
        Entry entry;
        lock (_lock)
        {
            if (!_entries.TryGetValue(key, out entry))
                _entries[key] = entry = new Entry();
            entry.Users++;
        }

        try
        {
            await entry.Semaphore.WaitAsync(ct);
            try
            {
                return await action();
            }
            finally
            {
                entry.Semaphore.Release();
            }
        }
        finally
        {
            lock (_lock)
            {
                if (--entry.Users == 0)
                    _entries.Remove(key);
            }
        }
    }
}
