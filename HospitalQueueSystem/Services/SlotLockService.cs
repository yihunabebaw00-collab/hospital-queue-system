using System.Collections.Concurrent;

namespace HospitalQueueSystem.Services;

/// <summary>
/// Thread-safe per-slot locking service to prevent double-booking race conditions
/// when multiple patients select the same doctor, date, and time slot concurrently.
/// </summary>
public class SlotLockService
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    public async Task<IDisposable> AcquireLockAsync(int doctorId, DateOnly date, string timeSlot, CancellationToken ct = default)
    {
        var key = $"{doctorId}:{date:yyyy-MM-dd}:{timeSlot}";
        var semaphore = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(ct);
        return new Releaser(semaphore);
    }

    private sealed class Releaser : IDisposable
    {
        private readonly SemaphoreSlim _semaphore;
        public Releaser(SemaphoreSlim semaphore) => _semaphore = semaphore;
        public void Dispose() => _semaphore.Release();
    }
}
