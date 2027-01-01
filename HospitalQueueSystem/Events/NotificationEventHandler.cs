using HospitalQueueSystem.Data;
using HospitalQueueSystem.Hubs;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.SignalR;

namespace HospitalQueueSystem.Events;

/// <summary>
/// Event subscriber that records bilingual EventLog entries and sends scoped SignalR updates:
/// - Public waiting-room TV board receives ONLY anonymized ticketNumber / roomNumber (NO patient names!)
/// - Authenticated staff/patient groups receive full event messages.
/// </summary>
public class NotificationEventHandler
{
    private readonly ApplicationDbContext _db;
    private readonly IHubContext<QueueHub> _hubContext;
    private readonly ILogger<NotificationEventHandler> _logger;

    public NotificationEventHandler(
        ApplicationDbContext db,
        IHubContext<QueueHub> hubContext,
        ILogger<NotificationEventHandler> logger)
    {
        _db = db;
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task OnAppointmentBookedAsync(object? sender, AppointmentBookedEventArgs e)
    {
        var log = new EventLog
        {
            EventType = "AppointmentBooked",
            EntityName = nameof(Appointment),
            EntityId = e.AppointmentId,
            DescriptionEn = $"Appointment {e.ReferenceCode} booked for {e.PatientName} with {e.DoctorNameEn} on {e.AppointmentDate:yyyy-MM-dd} at {e.TimeSlot}.",
            DescriptionAm = $"ቀጠሮ {e.ReferenceCode} ለ{e.PatientName} ከ{e.DoctorNameAm} ጋር በ{e.AppointmentDate:yyyy-MM-dd} በ{e.TimeSlot} ሰዓት ተይዟል።",
            TriggeredBy = "PatientPortal",
            OccurredAt = e.BookedAt
        };

        _db.EventLogs.Add(log);
        await _db.SaveChangesAsync();

        _logger.LogInformation("Event AppointmentBooked: {Ref}", e.ReferenceCode);

        await _hubContext.Clients.Groups("role-Receptionist", "role-Doctor", "role-OperationsAdmin").SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "AppointmentBooked",
            referenceCode = e.ReferenceCode,
            messageEn = log.DescriptionEn,
            messageAm = log.DescriptionAm,
            occurredAt = log.OccurredAt
        });
    }

    public async Task OnAppointmentCancelledAsync(object? sender, AppointmentCancelledEventArgs e)
    {
        var log = new EventLog
        {
            EventType = "AppointmentCancelled",
            EntityName = nameof(Appointment),
            EntityId = e.AppointmentId,
            DescriptionEn = $"Appointment {e.ReferenceCode} for {e.PatientName} ({e.AppointmentDate:yyyy-MM-dd} {e.TimeSlot}) was cancelled; slot released.",
            DescriptionAm = $"የ{e.PatientName} ቀጠሮ {e.ReferenceCode} ({e.AppointmentDate:yyyy-MM-dd} {e.TimeSlot}) ተሰርዟል፤ ሰዓቱም ክፍት ሆኗል።",
            TriggeredBy = "PatientPortal",
            OccurredAt = e.CancelledAt
        };

        _db.EventLogs.Add(log);
        await _db.SaveChangesAsync();

        await _hubContext.Clients.Groups("role-Receptionist", "role-Doctor", "role-OperationsAdmin").SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "AppointmentCancelled",
            referenceCode = e.ReferenceCode,
            messageEn = log.DescriptionEn,
            messageAm = log.DescriptionAm,
            occurredAt = log.OccurredAt
        });
    }

    public async Task OnPatientCheckedInAsync(object? sender, PatientCheckedInEventArgs e)
    {
        var modeEn = e.IsWalkIn ? "walk-in" : "booked appointment";
        var modeAm = e.IsWalkIn ? "ያለ ቀጠሮ" : "በቀጠሮ";

        var log = new EventLog
        {
            EventType = "PatientCheckedIn",
            EntityName = nameof(QueueTicket),
            EntityId = e.TicketId,
            DescriptionEn = $"Ticket {e.TicketNumber} issued for {e.PatientName} ({modeEn}, Priority: {e.Priority}) -> {e.RoomNumber}.",
            DescriptionAm = $"ትኬት {e.TicketNumber} ለ{e.PatientName} ({modeAm}፣ ቅድሚያ: {e.Priority}) ወደ {e.RoomNumber} ተሰጥቷል።",
            TriggeredBy = "Receptionist",
            OccurredAt = e.CheckedInAt
        };

        _db.EventLogs.Add(log);
        await _db.SaveChangesAsync();

        await _hubContext.Clients.Groups("role-Receptionist", "role-Doctor", "role-OperationsAdmin").SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "PatientCheckedIn",
            ticketNumber = e.TicketNumber,
            departmentCode = e.DepartmentCode,
            roomNumber = e.RoomNumber,
            messageEn = log.DescriptionEn,
            messageAm = log.DescriptionAm,
            occurredAt = log.OccurredAt
        });

        await _hubContext.Clients.Group(QueueHub.PublicDisplayGroup).SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "QueueChanged",
            ticketNumber = e.TicketNumber,
            departmentCode = e.DepartmentCode
        });
    }

    public async Task OnPatientCalledAsync(object? sender, PatientCalledEventArgs e)
    {
        var log = new EventLog
        {
            EventType = "PatientCalled",
            EntityName = nameof(QueueTicket),
            EntityId = e.TicketId,
            DescriptionEn = $"Ticket {e.TicketNumber} ({e.PatientName}) called to {e.RoomNumber} by {e.DoctorNameEn}.",
            DescriptionAm = $"ትኬት {e.TicketNumber} ({e.PatientName}) በ{e.DoctorNameAm} ወደ {e.RoomNumber} ተጠርቷል።",
            TriggeredBy = e.DoctorNameEn,
            OccurredAt = e.CalledAt
        };

        _db.EventLogs.Add(log);
        await _db.SaveChangesAsync();

        _logger.LogInformation("Event PatientCalled: {Ticket} -> {Room}", e.TicketNumber, e.RoomNumber);

        // Anonymized payload for public waiting room TV board (NO patientName!)
        var publicPayload = new
        {
            eventType = "PatientCalled",
            ticketNumber = e.TicketNumber,
            doctorNameEn = e.DoctorNameEn,
            doctorNameAm = e.DoctorNameAm,
            departmentCode = e.DepartmentCode,
            departmentNameEn = e.DepartmentNameEn,
            departmentNameAm = e.DepartmentNameAm,
            roomNumber = e.RoomNumber,
            calledAt = e.CalledAt
        };

        await _hubContext.Clients.Group(QueueHub.PublicDisplayGroup).SendAsync("PatientCalled", publicPayload);
        await _hubContext.Clients.Group($"dept-{e.DepartmentCode.ToUpperInvariant()}").SendAsync("PatientCalled", publicPayload);
        await _hubContext.Clients.Groups("role-Receptionist", "role-Doctor", "role-OperationsAdmin", $"ticket-{e.TicketNumber.ToUpperInvariant()}")
            .SendAsync("ReceiveQueueUpdate", new
            {
                eventType = "PatientCalled",
                ticketNumber = e.TicketNumber,
                departmentCode = e.DepartmentCode,
                roomNumber = e.RoomNumber,
                messageEn = $"Ticket {e.TicketNumber} called to {e.RoomNumber}",
                messageAm = $"ትኬት {e.TicketNumber} ወደ {e.RoomNumber} ተጠርቷል"
            });
    }

    public async Task OnQueueUpdatedAsync(object? sender, QueueUpdatedEventArgs e)
    {
        var log = new EventLog
        {
            EventType = e.Reason,
            EntityName = nameof(QueueTicket),
            DescriptionEn = e.DescriptionEn,
            DescriptionAm = e.DescriptionAm,
            TriggeredBy = e.TriggeredBy,
            OccurredAt = e.UpdatedAt
        };

        _db.EventLogs.Add(log);
        await _db.SaveChangesAsync();

        await _hubContext.Clients.Groups("role-Receptionist", "role-Doctor", "role-OperationsAdmin", "role-FinanceOfficer").SendAsync("ReceiveQueueUpdate", new
        {
            eventType = e.Reason,
            ticketNumber = e.TicketNumber,
            departmentCode = e.DepartmentCode,
            messageEn = e.DescriptionEn,
            messageAm = e.DescriptionAm,
            occurredAt = e.UpdatedAt
        });

        await _hubContext.Clients.Group(QueueHub.PublicDisplayGroup).SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "QueueChanged",
            departmentCode = e.DepartmentCode
        });
    }
}
