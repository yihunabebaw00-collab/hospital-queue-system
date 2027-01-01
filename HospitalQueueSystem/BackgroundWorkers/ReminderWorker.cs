using HospitalQueueSystem.Data;
using HospitalQueueSystem.Hubs;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.BackgroundWorkers;

/// <summary>
/// Timer-driven worker using HospitalClock (EAT) and INotificationSender (SMS/Email ready).
/// </summary>
public class ReminderWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHubContext<QueueHub> _hubContext;
    private readonly IConfiguration _config;
    private readonly ILogger<ReminderWorker> _logger;
    private readonly SystemHealthTracker _healthTracker;
    private readonly INotificationSender _sender;

    public ReminderWorker(
        IServiceScopeFactory scopeFactory,
        IHubContext<QueueHub> hubContext,
        IConfiguration config,
        ILogger<ReminderWorker> logger,
        SystemHealthTracker healthTracker,
        INotificationSender sender)
    {
        _scopeFactory = scopeFactory;
        _hubContext = hubContext;
        _config = config;
        _logger = logger;
        _healthTracker = healthTracker;
        _sender = sender;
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
        var today = HospitalClock.Today;
        var now = HospitalClock.LocalNow;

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

                    var msgEn = $"Reminder: your appointment {apt.ReferenceCode} is at {apt.TimeSlot} today.";
                    var msgAm = $"ማስታወሻ፡ ቀጠሮዎ {apt.ReferenceCode} ዛሬ በ{apt.TimeSlot} ሰዓት ነው።";
                    var isAm = apt.Patient?.PreferredLanguage == "am";

                    if (!string.IsNullOrWhiteSpace(apt.Patient?.PhoneNumber))
                        await _sender.SendSmsAsync(apt.Patient.PhoneNumber, isAm ? msgAm : msgEn, ct);
                    if (!string.IsNullOrWhiteSpace(apt.Patient?.Email))
                        await _sender.SendEmailAsync(apt.Patient.Email, $"Appointment Reminder {apt.ReferenceCode}", isAm ? msgAm : msgEn, ct);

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

                    var patientUser = await db.AppUsers.FirstOrDefaultAsync(u => u.Role == UserRole.Patient && u.PatientId == apt.PatientId, ct);
                    if (patientUser != null)
                    {
                        await _hubContext.Clients.Group($"user-{patientUser.Id}").SendAsync("ReceiveQueueUpdate", new
                        {
                            eventType = "AppointmentReminder",
                            referenceCode = apt.ReferenceCode,
                            messageEn = msgEn,
                            messageAm = msgAm
                        }, ct);
                    }
                }
            }
        }

        if (sentCount > 0)
            await db.SaveChangesAsync(ct);
    }
}
