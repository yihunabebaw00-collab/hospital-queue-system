using HospitalQueueSystem.Data;
using HospitalQueueSystem.Hubs;
using HospitalQueueSystem.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.BackgroundWorkers;

/// <summary>
/// Timer-driven background worker that monitors called patients and automatically
/// marks unanswered calls as No-Show after the configured timeout.
/// </summary>
public class QueueTimeoutWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHubContext<QueueHub> _hubContext;
    private readonly IConfiguration _config;
    private readonly ILogger<QueueTimeoutWorker> _logger;
    private readonly Services.SystemHealthTracker _healthTracker;

    public QueueTimeoutWorker(
        IServiceScopeFactory scopeFactory,
        IHubContext<QueueHub> hubContext,
        IConfiguration config,
        ILogger<QueueTimeoutWorker> logger,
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
        _healthTracker.BeatTimeoutWorker();

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                _healthTracker.BeatTimeoutWorker();
                await CheckExpiredCallsAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Error in QueueTimeoutWorker");
            }
        }
    }

    private async Task CheckExpiredCallsAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var settings = await db.SystemSettings.FirstOrDefaultAsync(ct);
        var timeoutMinutes = settings?.NoShowTimeoutMinutes ?? _config.GetValue("QueueSettings:NoShowTimeoutMinutes", 10);
        var cutoff = DateTime.UtcNow.AddMinutes(-timeoutMinutes);

        var expiredTickets = await db.QueueTickets
            .Include(q => q.Appointment)
            .Where(q => q.Status == QueueStatus.Called && q.CalledAt != null && q.CalledAt < cutoff)
            .ToListAsync(ct);

        if (expiredTickets.Count == 0)
            return;

        foreach (var ticket in expiredTickets)
        {
            ticket.Status = QueueStatus.NoShow;
            ticket.CompletedAt = DateTime.UtcNow;
            if (ticket.Appointment != null)
                ticket.Appointment.Status = AppointmentStatus.NoShow;

            db.EventLogs.Add(new EventLog
            {
                EventType = "AutoNoShowTimeout",
                EntityName = nameof(QueueTicket),
                EntityId = ticket.Id,
                DescriptionEn = $"Ticket {ticket.TicketNumber} automatically marked No-Show after {timeoutMinutes} minutes without response.",
                DescriptionAm = $"ትኬት {ticket.TicketNumber} ከ{timeoutMinutes} ደቂቃ በኋላ ምላሽ ባለመኖሩ በራሱ 'አልመጣም (No-Show)' ተብሏል።",
                TriggeredBy = nameof(QueueTimeoutWorker)
            });
        }

        await db.SaveChangesAsync(ct);

        await _hubContext.Clients.All.SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "AutoNoShowTimeout",
            count = expiredTickets.Count
        }, ct);
    }
}
