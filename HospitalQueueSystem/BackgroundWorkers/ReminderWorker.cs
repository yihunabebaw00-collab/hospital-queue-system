using HospitalQueueSystem.Data;
using HospitalQueueSystem.Hubs;
using HospitalQueueSystem.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.BackgroundWorkers;

/// <summary>
/// Timer-driven background worker that emits reminder events for upcoming appointments.
/// </summary>
public class ReminderWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHubContext<QueueHub> _hubContext;
    private readonly IConfiguration _config;
    private readonly ILogger<ReminderWorker> _logger;
    private readonly Services.SystemHealthTracker _healthTracker;

    public ReminderWorker(
        IServiceScopeFactory scopeFactory,
        IHubContext<QueueHub> hubContext,
        IConfiguration config,
        ILogger<ReminderWorker> logger,
        Services.SystemHealthTracker healthTracker)
    {
        _scopeFactory = scopeFactory;
        _hubContext = hubContext;
        _config = config;
        _logger = logger;
        _healthTracker = healthTracker;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var intervalSec = _config.GetValue("QueueSettings:WorkerIntervalSeconds", 30);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(intervalSec));
        _healthTracker.BeatReminderWorker();

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                _healthTracker.BeatReminderWorker();
                await ProcessUpcomingRemindersAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Error in ReminderWorker");
            }
        }
    }

    private async Task ProcessUpcomingRemindersAsync(CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var now = DateTime.Now;

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var settings = await db.SystemSettings.FirstOrDefaultAsync(ct);
        var leadMinutes = settings?.ReminderLeadMinutes ?? _config.GetValue("QueueSettings:ReminderLeadMinutes", 60);

        var bookedToday = await db.Appointments
            .Include(a => a.Patient)
            .Include(a => a.Doctor)
            .Where(a => a.AppointmentDate == today && a.Status == AppointmentStatus.Booked && !a.ReminderSent)
            .ToListAsync(ct);

        var sentCount = 0;
        foreach (var apt in bookedToday)
        {
            if (TimeOnly.TryParse(apt.TimeSlot, out var slotTime))
            {
                var appointmentDateTime = today.ToDateTime(slotTime);
                var minutesUntil = (appointmentDateTime - now).TotalMinutes;
                if (minutesUntil is >= 0 and <= 120 && minutesUntil <= leadMinutes)
                {
                    apt.ReminderSent = true;
                    sentCount++;

                    var log = new EventLog
                    {
                        EventType = "AppointmentReminder",
                        EntityName = nameof(Appointment),
                        EntityId = apt.Id,
                        DescriptionEn = $"Reminder sent to {apt.Patient?.FullName} for appointment {apt.ReferenceCode} at {apt.TimeSlot}.",
                        DescriptionAm = $"ለ{apt.Patient?.FullName} ለቀጠሮ {apt.ReferenceCode} በ{apt.TimeSlot} ሰዓት የማስታወሻ መልእክት ተልኳል።",
                        TriggeredBy = nameof(ReminderWorker)
                    };
                    db.EventLogs.Add(log);

                    await _hubContext.Clients.All.SendAsync("ReceiveQueueUpdate", new
                    {
                        eventType = "AppointmentReminder",
                        referenceCode = apt.ReferenceCode,
                        messageEn = log.DescriptionEn,
                        messageAm = log.DescriptionAm
                    }, ct);
                }
            }
        }

        if (sentCount > 0)
            await db.SaveChangesAsync(ct);
    }
}
