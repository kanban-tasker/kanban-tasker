namespace KanbanTasker.Application.Workspaces;

internal sealed class KeyedAsyncLock<TKey>
    where TKey : notnull
{
    private readonly object sync = new();
    private readonly Dictionary<TKey, Entry> entries = [];

    internal int ActiveKeyCount
    {
        get
        {
            lock (sync)
            {
                return entries.Count;
            }
        }
    }

    internal async ValueTask<IDisposable> AcquireAsync(
        TKey key,
        CancellationToken cancellationToken = default)
    {
        var entry = AddReference(key);
        try
        {
            await entry.Semaphore.WaitAsync(cancellationToken);
            return new Releaser(this, key, entry);
        }
        catch
        {
            ReleaseReference(key, entry);
            throw;
        }
    }

    private Entry AddReference(TKey key)
    {
        lock (sync)
        {
            if (!entries.TryGetValue(key, out var entry))
            {
                entry = new Entry();
                entries.Add(key, entry);
            }

            entry.ReferenceCount++;
            return entry;
        }
    }

    private void Release(TKey key, Entry entry)
    {
        entry.Semaphore.Release();
        ReleaseReference(key, entry);
    }

    private void ReleaseReference(TKey key, Entry entry)
    {
        lock (sync)
        {
            entry.ReferenceCount--;
            if (entry.ReferenceCount != 0)
            {
                return;
            }

            if (entries.TryGetValue(key, out var current) && ReferenceEquals(current, entry))
            {
                entries.Remove(key);
                entry.Semaphore.Dispose();
            }
        }
    }

    private sealed class Entry
    {
        internal SemaphoreSlim Semaphore { get; } = new(1, 1);

        internal int ReferenceCount { get; set; }
    }

    private sealed class Releaser(
        KeyedAsyncLock<TKey> owner,
        TKey key,
        Entry entry) : IDisposable
    {
        private KeyedAsyncLock<TKey>? owner = owner;

        public void Dispose()
        {
            Interlocked.Exchange(ref owner, null)?.Release(key, entry);
        }
    }
}
