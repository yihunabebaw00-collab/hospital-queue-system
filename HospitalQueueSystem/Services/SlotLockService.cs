using System.Collections.Concurrent;

namespace HospitalQueueSystem.Services;

/// <summary>
/// Reference-counted per-slot locking service that cleans up idle semaphores to prevent memory leaks.
/// Note: For multi-server deployments, replace with a distributed lock (e.g., Redis/PostgreSQL advisory lock).
/// </summary>
public class SlotLockService
{
    private sealed class Entry
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int RefCount;
    }

    private readonly ConcurrentDictionary<string, Entry> _locks = new();

    public async Task<IDisposable> AcquireLockAsync(int doctorId, DateOnly date, string timeSlot, CancellationToken ct = default)
    {
        var key = $"{doctorId}:{date:yyyy-MM-dd}:{timeSlot}";
        Entry entry;
        while (true)
        {
            entry = _locks.GetOrAdd(key, _ => new Entry());
            var count = Interlocked.Increment(ref entry.RefCount);
            if (count > 0 && _locks.TryGetValue(key, out var current) && ReferenceEquals(current, entry))
                break;
            Interlocked.Decrement(ref entry.RefCount);
        }

        try
        {
            await entry.Semaphore.WaitAsync(ct);
            return new Releaser(this, key, entry);
        }
        catch
        {
            Cleanup(key, entry);
            throw;
        }
    }

    private void Cleanup(string key, Entry entry)
    {
        if (Interlocked.Decrement(ref entry.RefCount) == 0)
        {
            if (_locks.TryRemove(new KeyValuePair<string, Entry>(key, entry)))
                entry.Semaphore.Dispose();
        }
    }

    private sealed class Releaser : IDisposable
    {
        private readonly SlotLockService _owner;
        private readonly string _key;
        private readonly Entry _entry;
        private int _disposed;

        public Releaser(SlotLockService owner, string key, Entry entry)
        {
            _owner = owner;
            _key = key;
            _entry = entry;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _entry.Semaphore.Release();
            _owner.Cleanup(_key, _entry);
        }
    }
}
