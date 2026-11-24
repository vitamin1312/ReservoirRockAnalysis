namespace CsharpBackend.Utils;

internal static class ImageOperationLock
{
    // Only entry bookkeeping uses this monitor; each image has its own semaphore.
    private static readonly Dictionary<int, Entry> Entries = new();

    public static async ValueTask<IDisposable> Acquire(int id, CancellationToken cancellationToken)
    {
        Entry entry;
        lock (Entries)
        {
            if (!Entries.TryGetValue(id, out entry!))
                Entries.Add(id, entry = new Entry(id));
            entry.References++;
        }

        try
        {
            await entry.Semaphore.WaitAsync(cancellationToken);
            return entry;
        }
        catch
        {
            RemoveReference(entry);
            throw;
        }
    }

    private static void RemoveReference(Entry entry)
    {
        lock (Entries)
        {
            if (--entry.References == 0)
            {
                Entries.Remove(entry.Id);
                entry.Semaphore.Dispose();
            }
        }
    }

    private sealed class Entry(int id) : IDisposable
    {
        public int Id { get; } = id;
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int References { get; set; }

        public void Dispose()
        {
            Semaphore.Release();
            RemoveReference(this);
        }
    }
}
