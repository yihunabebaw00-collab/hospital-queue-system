using System.Security.Claims;
using System.Text;
using HospitalQueueSystem.Data;
using HospitalQueueSystem.Events;
using HospitalQueueSystem.Hubs;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Controllers;

[Authorize(Roles = "OperationsAdmin")]
public class OperationsAdminController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly AppointmentService _appointmentService;
    private readonly QueueService _queueService;
    private readonly AuthService _auth;
    private readonly HospitalEventEmitter _emitter;
    private readonly LocalizationService _loc;
    private readonly IHubContext<QueueHub> _hub;

    public OperationsAdminController(
        ApplicationDbContext db,
        AppointmentService appointmentService,
        QueueService queueService,
        AuthService auth,
        HospitalEventEmitter emitter,
        LocalizationService loc,
        IHubContext<QueueHub> hub)
    {
        _db = db;
        _appointmentService = appointmentService;
        _queueService = queueService;
        _auth = auth;
        _emitter = emitter;
        _loc = loc;
        _hub = hub;
    }

    private string Actor => User.FindFirstValue(ClaimTypes.Email) ?? "OperationsAdmin";

    public async Task<IActionResult> Index()
    {
        var vm = new OperationsAdminViewModel
        {
            Departments = await _db.Departments.OrderBy(d => d.NameEn).ToListAsync(),
            Doctors = await _db.Doctors.Include(d => d.Department).OrderBy(d => d.FullNameEn).ToListAsync(),
            DoctorSchedules = await _db.DoctorSchedules.Include(s => s.Doctor).OrderBy(s => s.DoctorId).ThenBy(s => s.DayOfWeek).ToListAsync(),
            Appointments = await _db.Appointments
                .Include(a => a.Patient)
                .Include(a => a.Doctor)
                .Include(a => a.Department)
                .OrderByDescending(a => a.AppointmentDate)
                .ThenBy(a => a.TimeSlot)
                .Take(40)
                .ToListAsync(),
            ActiveQueue = await _db.QueueTickets
                .Include(q => q.Patient)
                .Include(q => q.Doctor)
                .Include(q => q.Department)
                .Where(q => q.Status == QueueStatus.Waiting || q.Status == QueueStatus.Called || q.Status == QueueStatus.InConsultation)
                .OrderByDescending(q => q.Priority)
                .ThenBy(q => q.JoinedAt)
                .ToListAsync(),
            Holidays = await _db.Holidays.OrderBy(h => h.HolidayDate).ToListAsync(),
            Patients = await _db.Patients.OrderBy(p => p.FullName).ToListAsync(),
            Referrals = await _db.Referrals
                .Include(r => r.Patient)
                .Include(r => r.FromDoctor)
                .Include(r => r.ToDoctor)
                .OrderBy(r => r.Status)
                .ThenByDescending(r => r.CreatedAt)
                .Take(40)
                .ToListAsync(),
            ReceivedReports = await _db.ReportDeliveries
                .Where(rd => rd.RecipientRole == UserRole.OperationsAdmin)
                .OrderByDescending(rd => rd.DeliveredAt)
                .Take(20)
                .ToListAsync(),
            Notifications = await _db.Notifications
                .Where(n => n.TargetRole == UserRole.OperationsAdmin || (n.IsBroadcast && n.TargetRole == null))
                .OrderByDescending(n => n.SentAt)
                .Take(20)
                .ToListAsync(),
            Medications = await _db.Medications.OrderBy(m => m.NameEn).ToListAsync(),
            RecentInvoices = await _db.BillingInvoices.Include(b => b.Patient).OrderByDescending(b => b.CreatedAt).Take(20).ToListAsync()
        };

        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RegisterDoctor(RegisterDoctorInput input)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var doctor = new Doctor
        {
            FullNameEn = input.FullNameEn.Trim(),
            FullNameAm = input.FullNameAm.Trim(),
            SpecialtyEn = input.SpecialtyEn.Trim(),
            SpecialtyAm = input.SpecialtyAm.Trim(),
            RoomNumber = input.RoomNumber.Trim(),
            DepartmentId = input.DepartmentId,
            IsAvailable = true,
            IsActive = true
        };

        _db.Doctors.Add(doctor);
        await _db.SaveChangesAsync();

        foreach (var day in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday })
        {
            _db.DoctorSchedules.Add(new DoctorSchedule
            {
                DoctorId = doctor.Id,
                DayOfWeek = day,
                StartTime = "08:30",
                EndTime = "17:00",
                SlotDurationMinutes = 30,
                IsWorkingDay = true
            });
        }

        if (!string.IsNullOrWhiteSpace(input.LoginEmail) && !string.IsNullOrWhiteSpace(input.LoginPassword))
        {
            var email = input.LoginEmail.Trim().ToLowerInvariant();
            if (!await _db.AppUsers.AnyAsync(u => u.Email.ToLower() == email))
            {
                var docUser = new AppUser
                {
                    FullName = doctor.FullNameEn,
                    Email = email,
                    PhoneNumber = "0900000000",
                    Role = UserRole.Doctor,
                    DoctorId = doctor.Id,
                    PreferredLanguage = "en",
                    IsActive = true
                };
                docUser.PasswordHash = _auth.HashPassword(docUser, input.LoginPassword);
                _db.AppUsers.Add(docUser);
            }
        }
        await _db.SaveChangesAsync();

        // Loose-coupled domain event: doctorAdded
        await _emitter.EmitDoctorEventAsync(new DoctorLifecycleEventArgs
        {
            EventName = "doctorAdded",
            DoctorId = doctor.Id,
            DoctorNameEn = doctor.FullNameEn,
            DoctorNameAm = doctor.FullNameAm,
            DetailsEn = $"Doctor registered: {doctor.FullNameEn} ({doctor.RoomNumber}).",
            DetailsAm = $"ዶክተር ተመዝግቧል: {doctor.FullNameAm} ({doctor.RoomNumber})።",
            TriggeredBy = Actor
        });

        TempData["Success"] = _loc["DoctorRegisteredSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetDoctorSchedule(int doctorId, DayOfWeek dayOfWeek, string startTime, string endTime, int slotDurationMinutes = 30, bool isWorkingDay = true)
    {
        var doc = await _db.Doctors.FindAsync(doctorId);
        if (doc == null)
        {
            TempData["Error"] = _loc["DoctorUnavailable"];
            return RedirectToAction(nameof(Index));
        }

        var schedule = await _db.DoctorSchedules.FirstOrDefaultAsync(s => s.DoctorId == doctorId && s.DayOfWeek == dayOfWeek);
        if (schedule == null)
        {
            schedule = new DoctorSchedule { DoctorId = doctorId, DayOfWeek = dayOfWeek };
            _db.DoctorSchedules.Add(schedule);
        }

        schedule.StartTime = string.IsNullOrWhiteSpace(startTime) ? "08:30" : startTime.Trim();
        schedule.EndTime = string.IsNullOrWhiteSpace(endTime) ? "17:00" : endTime.Trim();
        schedule.SlotDurationMinutes = Math.Clamp(slotDurationMinutes, 10, 120);
        schedule.IsWorkingDay = isWorkingDay;
        await _db.SaveChangesAsync();

        // Loose-coupled domain event: scheduleUpdated
        await _emitter.EmitDoctorEventAsync(new DoctorLifecycleEventArgs
        {
            EventName = "scheduleUpdated",
            DoctorId = doc.Id,
            DoctorNameEn = doc.FullNameEn,
            DoctorNameAm = doc.FullNameAm,
            DetailsEn = $"{doc.FullNameEn} schedule for {dayOfWeek}: {schedule.StartTime}-{schedule.EndTime} (Working={isWorkingDay}).",
            DetailsAm = $"የ{doc.FullNameAm} የ{dayOfWeek} መርሐግብር {schedule.StartTime}-{schedule.EndTime} ተዘምኗል።",
            TriggeredBy = Actor
        });

        TempData["Success"] = _loc["ScheduleUpdatedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetDoctorOnLeave(int doctorId, bool onLeave, DateOnly? leaveStartDate, DateOnly? leaveEndDate, string? leaveReason)
    {
        var doc = await _db.Doctors.FindAsync(doctorId);
        if (doc == null)
        {
            TempData["Error"] = _loc["DoctorUnavailable"];
            return RedirectToAction(nameof(Index));
        }

        doc.IsOnLeave = onLeave;
        doc.LeaveStartDate = onLeave ? (leaveStartDate ?? DateOnly.FromDateTime(DateTime.Today)) : null;
        doc.LeaveEndDate = onLeave ? (leaveEndDate ?? DateOnly.FromDateTime(DateTime.Today.AddDays(3))) : null;
        doc.LeaveReason = onLeave ? leaveReason?.Trim() : null;
        doc.IsAvailable = !onLeave && doc.IsActive;
        await _db.SaveChangesAsync();

        // Loose-coupled domain event: doctorOnLeave
        await _emitter.EmitDoctorEventAsync(new DoctorLifecycleEventArgs
        {
            EventName = onLeave ? "doctorOnLeave" : "scheduleUpdated",
            DoctorId = doc.Id,
            DoctorNameEn = doc.FullNameEn,
            DoctorNameAm = doc.FullNameAm,
            DetailsEn = onLeave
                ? $"{doc.FullNameEn} set on leave ({doc.LeaveStartDate:yyyy-MM-dd} to {doc.LeaveEndDate:yyyy-MM-dd})."
                : $"{doc.FullNameEn} returned from leave.",
            DetailsAm = onLeave
                ? $"{doc.FullNameAm} በእረፍት/ፈቃድ ላይ ተመድበዋል።"
                : $"{doc.FullNameAm} ከፈቃድ ተመልሰዋል።",
            TriggeredBy = Actor
        });

        TempData["Success"] = _loc["DoctorLeaveUpdatedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeactivateDoctor(int doctorId)
    {
        var doc = await _db.Doctors.FindAsync(doctorId);
        if (doc == null)
        {
            TempData["Error"] = _loc["DoctorUnavailable"];
            return RedirectToAction(nameof(Index));
        }

        doc.IsActive = !doc.IsActive;
        doc.IsAvailable = doc.IsActive && !doc.IsOnLeave;
        await _db.SaveChangesAsync();

        // Loose-coupled domain event: doctorDeleted (on deactivate) or doctorAdded (on reactivate)
        await _emitter.EmitDoctorEventAsync(new DoctorLifecycleEventArgs
        {
            EventName = doc.IsActive ? "doctorAdded" : "doctorDeleted",
            DoctorId = doc.Id,
            DoctorNameEn = doc.FullNameEn,
            DoctorNameAm = doc.FullNameAm,
            DetailsEn = doc.IsActive
                ? $"{doc.FullNameEn} reactivated."
                : $"{doc.FullNameEn} deactivated/removed from active service.",
            DetailsAm = doc.IsActive
                ? $"{doc.FullNameAm} እንደገና ነቅተዋል።"
                : $"{doc.FullNameAm} ከንቁ አገልግሎት ታግደዋል/ተሰርዘዋል።",
            TriggeredBy = Actor
        });

        TempData["Success"] = doc.IsActive ? _loc["DoctorActivatedSuccess"] : _loc["DoctorDeactivatedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApproveReferral(int referralId, string? reviewNotes)
    {
        var referral = await _db.Referrals
            .Include(r => r.Patient)
            .Include(r => r.FromDoctor)
            .Include(r => r.ToDoctor)
            .FirstOrDefaultAsync(r => r.Id == referralId);

        if (referral == null)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        referral.Status = ReferralStatus.Approved;
        referral.ReviewedAt = DateTime.UtcNow;
        referral.ReviewedBy = Actor;
        referral.ReviewNotes = reviewNotes?.Trim();
        await _db.SaveChangesAsync();

        await _emitter.EmitReferralReviewedAsync(new ReferralEventArgs
        {
            EventName = "referralApproved",
            ReferralId = referral.Id,
            ReferenceCode = referral.ReferenceCode,
            ReferralType = referral.ReferralType,
            PatientId = referral.PatientId,
            PatientName = referral.Patient?.FullName ?? "Patient",
            PatientEmail = referral.Patient?.Email,
            PatientPhone = referral.Patient?.PhoneNumber ?? string.Empty,
            FromDoctorId = referral.FromDoctorId,
            FromDoctorNameEn = referral.FromDoctor?.FullNameEn ?? string.Empty,
            FromDoctorNameAm = referral.FromDoctor?.FullNameAm ?? string.Empty,
            ToDoctorId = referral.ToDoctorId,
            ToDoctorNameEn = referral.ToDoctor?.FullNameEn,
            ToDoctorNameAm = referral.ToDoctor?.FullNameAm,
            TargetFacilityOrSpecialty = referral.TargetFacilityOrSpecialty,
            Reason = referral.Reason,
            TriggeredBy = Actor,
            OccurredAt = DateTime.UtcNow
        });

        TempData["Success"] = _loc["ReferralApprovedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelReferral(int referralId, string? reviewNotes)
    {
        var referral = await _db.Referrals
            .Include(r => r.Patient)
            .Include(r => r.FromDoctor)
            .Include(r => r.ToDoctor)
            .FirstOrDefaultAsync(r => r.Id == referralId);

        if (referral == null)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        referral.Status = ReferralStatus.Cancelled;
        referral.ReviewedAt = DateTime.UtcNow;
        referral.ReviewedBy = Actor;
        referral.ReviewNotes = reviewNotes?.Trim();
        await _db.SaveChangesAsync();

        await _emitter.EmitReferralReviewedAsync(new ReferralEventArgs
        {
            EventName = "referralCancelled",
            ReferralId = referral.Id,
            ReferenceCode = referral.ReferenceCode,
            ReferralType = referral.ReferralType,
            PatientId = referral.PatientId,
            PatientName = referral.Patient?.FullName ?? "Patient",
            PatientEmail = referral.Patient?.Email,
            PatientPhone = referral.Patient?.PhoneNumber ?? string.Empty,
            FromDoctorId = referral.FromDoctorId,
            FromDoctorNameEn = referral.FromDoctor?.FullNameEn ?? string.Empty,
            FromDoctorNameAm = referral.FromDoctor?.FullNameAm ?? string.Empty,
            ToDoctorId = referral.ToDoctorId,
            ToDoctorNameEn = referral.ToDoctor?.FullNameEn,
            ToDoctorNameAm = referral.ToDoctor?.FullNameAm,
            TargetFacilityOrSpecialty = referral.TargetFacilityOrSpecialty,
            Reason = referral.Reason,
            TriggeredBy = Actor,
            OccurredAt = DateTime.UtcNow
        });

        TempData["Success"] = _loc["ReferralCancelledSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> DownloadReceivedReport(int deliveryId)
    {
        var delivery = await _db.ReportDeliveries.FirstOrDefaultAsync(rd =>
            rd.Id == deliveryId && rd.RecipientRole == UserRole.OperationsAdmin);

        if (delivery == null || string.IsNullOrEmpty(delivery.ContentCsv))
        {
            TempData["Error"] = _loc["ReportNotReadyError"];
            return RedirectToAction(nameof(Index));
        }

        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(delivery.ContentCsv)).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"OpsReport_{delivery.SystemReportId}_{DateTime.UtcNow:yyyyMMdd}.csv");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateAppointment(BookAppointmentInput input)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var (ok, key, apt) = await _appointmentService.BookAppointmentAsync(input, _loc.CurrentLang);
        TempData[ok ? "Success" : "Error"] = ok && apt != null ? $"{_loc[key]} ({apt.ReferenceCode})" : _loc[key];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelAppointment(int appointmentId)
    {
        var ok = await _appointmentService.CancelAppointmentAsync(appointmentId);
        TempData[ok ? "Success" : "Error"] = ok ? _loc["CancelSuccess"] : _loc["InvalidInputError"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RescheduleAppointment(int appointmentId, DateOnly newDate, string newSlot)
    {
        var (ok, key) = await _appointmentService.RescheduleAppointmentAsync(appointmentId, newDate, newSlot);
        TempData[ok ? "Success" : "Error"] = _loc[key];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateAppointmentStatus(int appointmentId, AppointmentStatus status)
    {
        var apt = await _db.Appointments.Include(a => a.Patient).FirstOrDefaultAsync(a => a.Id == appointmentId);
        if (apt == null)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        apt.Status = status;
        _db.EventLogs.Add(new EventLog
        {
            EventType = "AppointmentStatusUpdated",
            EntityName = nameof(Appointment),
            EntityId = apt.Id,
            DescriptionEn = $"Appointment {apt.ReferenceCode} status changed to {status}.",
            DescriptionAm = $"የቀጠሮ {apt.ReferenceCode} ሁኔታ ወደ {status} ተቀይሯል።",
            TriggeredBy = Actor
        });
        await _db.SaveChangesAsync();

        TempData["Success"] = _loc["AppointmentStatusUpdatedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CallNextPatient(int doctorId)
    {
        var (ok, key, ticket) = await _queueService.CallNextPatientAsync(doctorId);
        TempData[ok ? "Success" : "Error"] = ok && ticket != null
            ? $"{ticket.TicketNumber} -> {ticket.RoomNumber}"
            : _loc[key];

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddPatientToQueue(WalkInInput input)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var ticket = await _queueService.IssueWalkInTicketAsync(input, _loc.CurrentLang);
        TempData[ticket != null ? "Success" : "Error"] = ticket != null
            ? $"{_loc["WalkInSuccess"]} ({ticket.TicketNumber})"
            : _loc["InvalidInputError"];

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetPatientPriority(int ticketId, PriorityLevel priority)
    {
        var ticket = await _db.QueueTickets.Include(q => q.Department).FirstOrDefaultAsync(q => q.Id == ticketId);
        if (ticket == null)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        ticket.Priority = priority;
        _db.EventLogs.Add(new EventLog
        {
            EventType = "TicketPriorityChanged",
            EntityName = nameof(QueueTicket),
            EntityId = ticket.Id,
            DescriptionEn = $"Ticket {ticket.TicketNumber} priority changed to {priority}.",
            DescriptionAm = $"የትኬት {ticket.TicketNumber} ቅድሚያ ወደ {priority} ተቀይሯል።",
            TriggeredBy = Actor
        });
        await _db.SaveChangesAsync();

        await _hub.Clients.All.SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "TicketPriorityChanged",
            ticketNumber = ticket.TicketNumber,
            messageEn = $"Ticket {ticket.TicketNumber} priority updated to {priority}.",
            messageAm = $"የትኬት {ticket.TicketNumber} ቅድሚያ ወደ {priority} ተቀይሯል።"
        });

        TempData["Success"] = _loc["PriorityUpdatedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkPatientSkipped(int ticketId)
    {
        var ok = await _queueService.UpdateTicketStatusAsync(ticketId, QueueStatus.Skipped, Actor);
        TempData[ok ? "Success" : "Error"] = ok ? _loc["TicketSkippedSuccess"] : _loc["InvalidInputError"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ClearQueue(int? doctorId)
    {
        var query = _db.QueueTickets.Where(q => q.Status == QueueStatus.Waiting || q.Status == QueueStatus.Called);
        if (doctorId.HasValue && doctorId.Value > 0)
            query = query.Where(q => q.DoctorId == doctorId.Value);

        var tickets = await query.ToListAsync();
        foreach (var t in tickets)
        {
            t.Status = QueueStatus.Cancelled;
            t.CompletedAt = DateTime.UtcNow;
        }

        _db.EventLogs.Add(new EventLog
        {
            EventType = "QueueCleared",
            EntityName = nameof(QueueTicket),
            DescriptionEn = $"Cleared {tickets.Count} queue ticket(s)" + (doctorId.HasValue && doctorId > 0 ? $" for Doctor #{doctorId}" : " across hospital."),
            DescriptionAm = $"{tickets.Count} የወረፋ ትኬቶች ተሰርዘዋል/ጸድተዋል።",
            TriggeredBy = Actor
        });
        await _db.SaveChangesAsync();

        await _hub.Clients.All.SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "QueueCleared",
            messageEn = $"Queue cleared ({tickets.Count} tickets).",
            messageAm = $"ወረፋው ጸድቷል ({tickets.Count} ትኬቶች)።"
        });

        TempData["Success"] = _loc["QueueClearedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddHoliday(DateOnly holidayDate, string nameEn, string nameAm, bool isRecurring = false)
    {
        if (string.IsNullOrWhiteSpace(nameEn) || string.IsNullOrWhiteSpace(nameAm))
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var holiday = new Holiday
        {
            HolidayDate = holidayDate,
            NameEn = nameEn.Trim(),
            NameAm = nameAm.Trim(),
            IsRecurring = isRecurring,
            CreatedBy = Actor
        };

        _db.Holidays.Add(holiday);
        _db.EventLogs.Add(new EventLog
        {
            EventType = "HolidayAdded",
            EntityName = nameof(Holiday),
            DescriptionEn = $"Holiday added: {holiday.NameEn} on {holiday.HolidayDate:yyyy-MM-dd}.",
            DescriptionAm = $"በዓል/የዝግ ቀን ተጨምሯል: {holiday.NameAm} ({holiday.HolidayDate:yyyy-MM-dd})።",
            TriggeredBy = Actor
        });
        await _db.SaveChangesAsync();

        await _hub.Clients.All.SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "HolidayAdded",
            messageEn = $"Hospital holiday scheduled: {holiday.NameEn} ({holiday.HolidayDate:yyyy-MM-dd})",
            messageAm = $"የሆስፒታል በዓል ተጨምሯል: {holiday.NameAm}"
        });

        TempData["Success"] = _loc["HolidayAddedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteHoliday(int id)
    {
        var holiday = await _db.Holidays.FindAsync(id);
        if (holiday != null)
        {
            _db.Holidays.Remove(holiday);
            await _db.SaveChangesAsync();
            await _hub.Clients.All.SendAsync("ReceiveQueueUpdate", new { eventType = "HolidayDeleted" });
            TempData["Success"] = _loc["HolidayDeletedSuccess"];
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveMedication(int? id, string code, string nameEn, string nameAm, string unit, decimal unitPrice, int stockQuantity, int reorderLevel = 15, bool isActive = true)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(nameEn) || unitPrice <= 0)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        Medication? med = id.HasValue && id.Value > 0 ? await _db.Medications.FindAsync(id.Value) : null;
        if (med == null)
        {
            var normalizedCode = code.Trim().ToUpperInvariant();
            med = await _db.Medications.FirstOrDefaultAsync(m => m.Code == normalizedCode);
            if (med == null)
            {
                med = new Medication { Code = normalizedCode };
                _db.Medications.Add(med);
            }
        }

        med.NameEn = nameEn.Trim();
        med.NameAm = string.IsNullOrWhiteSpace(nameAm) ? nameEn.Trim() : nameAm.Trim();
        med.Unit = string.IsNullOrWhiteSpace(unit) ? "Pack" : unit.Trim();
        med.UnitPrice = unitPrice;
        med.StockQuantity = Math.Max(0, stockQuantity);
        med.ReorderLevel = Math.Max(1, reorderLevel);
        med.IsActive = isActive;
        med.UpdatedAt = DateTime.UtcNow;

        _db.EventLogs.Add(new EventLog
        {
            EventType = "medicationStockUpdated",
            EntityName = nameof(Medication),
            DescriptionEn = $"Medication {med.NameEn} ({med.Code}) updated: Price={med.UnitPrice:0.00} ETB, Stock={med.StockQuantity}.",
            DescriptionAm = $"መድኃኒት {med.NameAm} ({med.Code}) ተዘምኗል: ዋጋ={med.UnitPrice:0.00} ብር፣ ክምችት={med.StockQuantity}።",
            TriggeredBy = Actor
        });
        await _db.SaveChangesAsync();

        await _hub.Clients.All.SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "medicationStockUpdated",
            messageEn = $"Pharmacy catalog updated: {med.NameEn} (Stock: {med.StockQuantity})",
            messageAm = $"የፋርማሲ መድኃኒት ተዘምኗል: {med.NameAm} (ክምችት: {med.StockQuantity})"
        });

        TempData["Success"] = _loc["MedicationSavedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddDepartment(string code, string nameEn, string nameAm, string? descriptionEn, string? descriptionAm)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(nameEn) || string.IsNullOrWhiteSpace(nameAm))
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var normCode = code.Trim().ToUpperInvariant();
        if (await _db.Departments.AnyAsync(d => d.Code == normCode))
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var dept = new Department
        {
            Code = normCode,
            NameEn = nameEn.Trim(),
            NameAm = nameAm.Trim(),
            DescriptionEn = (descriptionEn ?? string.Empty).Trim(),
            DescriptionAm = (descriptionAm ?? string.Empty).Trim()
        };
        _db.Departments.Add(dept);
        _db.EventLogs.Add(new EventLog
        {
            EventType = "DepartmentAdded",
            EntityName = nameof(Department),
            DescriptionEn = $"Department {dept.NameEn} ({dept.Code}) added.",
            DescriptionAm = $"የህክምና ክፍል {dept.NameAm} ({dept.Code}) ተጨምሯል።",
            TriggeredBy = Actor
        });
        await _db.SaveChangesAsync();

        await _hub.Clients.All.SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "DepartmentAdded",
            messageEn = $"New department added: {dept.NameEn}",
            messageAm = $"አዲስ የህክምና ክፍል ተጨምሯል: {dept.NameAm}"
        });

        TempData["Success"] = _loc["DepartmentAddedSuccess"];
        return RedirectToAction(nameof(Index));
    }
}
