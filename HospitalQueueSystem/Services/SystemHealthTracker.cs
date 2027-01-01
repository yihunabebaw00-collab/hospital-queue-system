namespace HospitalQueueSystem.Services;

public class SystemHealthTracker
{
    public DateTime StartedAtUtc { get; } = DateTime.UtcNow;
    public DateTime? TimeoutWorkerLastBeat { get; private set; }
    public DateTime? ReminderWorkerLastBeat { get; private set; }

    public void BeatTimeoutWorker() => TimeoutWorkerLastBeat = DateTime.UtcNow;
    public void BeatReminderWorker() => ReminderWorkerLastBeat = DateTime.UtcNow;
}
