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
    private readonly PermissionService _permissions;
    private readonly IHubContext<QueueHub> _hub;

    public OperationsAdminController(
        ApplicationDbContext db,
        AppointmentService appointmentService,
        QueueService queueService,
        AuthService auth,
        HospitalEventEmitter emitter,
        LocalizationService loc,
        PermissionService permissions,
        IHubContext<QueueHub> hub)
    {
        _db = db;
        _appointmentService = appointmentService;
        _queueService = queueService;
        _auth = auth;
        _emitter = emitter;
        _loc = loc;
        _permissions = permissions;
        _hub = hub;
    }

    private string Actor => User.FindFirstValue(ClaimTypes.Email) ?? "OperationsAdmin";

    public async Task<IActionResult> Index()
    {
        var today = HospitalClock.Today;
        var vm = new OperationsAdminViewModel
        {
            Departments = await _db.Departments.OrderBy(d => d.NameEn).ToListAsync(),
            Doctors = await _db.Doctors.Include(d => d.Department).OrderBy(d => d.FullNameEn).ToListAsync(),
            DoctorSchedules = await _db.DoctorSchedules.Include(s => s.Doctor).OrderBy(s => s.DoctorId).ThenBy(s => s.DayOfWeek).ToListAsync(),
            Appointments = await _db.Appointments.Include(a => a.Patient).Include(a => a.Doctor).Include(a => a.Department).OrderByDescending(a => a.AppointmentDate).ThenBy(a => a.TimeSlot).Take(60).ToListAsync(),
            ActiveQueue = await _db.QueueTickets.Include(q => q.Patient).Include(q => q.Doctor).Include(q => q.Department).Where(q => q.VisitDate == today && (q.Status == QueueStatus.Waiting || q.Status == QueueStatus.Called || q.Status == QueueStatus.InConsultation || q.Status == QueueStatus.AwaitingPayment || q.Status == QueueStatus.AtLaboratory)).OrderByDescending(q => q.Priority).ThenBy(q => q.JoinedAt).ToListAsync(),
            Holidays = await _db.Holidays.OrderBy(h => h.HolidayDate).ToListAsync(),
            Patients = await _db.Patients.OrderBy(p => p.FullName).Take(100).ToListAsync(),
            Referrals = await _db.Referrals.Include(r => r.Patient).Include(r => r.FromDoctor).Include(r => r.ToDoctor).OrderBy(r => r.Status).ThenByDescending(r => r.CreatedAt).Take(40).ToListAsync(),
            ReceivedReports = await _db.ReportDeliveries.Where(rd => rd.RecipientRole == UserRole.OperationsAdmin).OrderByDescending(rd => rd.DeliveredAt).Take(20).ToListAsync(),
            Notifications = await _db.Notifications.Where(n => n.TargetRole == UserRole.OperationsAdmin || (n.IsBroadcast && n.TargetRole == null)).OrderByDescending(n => n.SentAt).Take(20).ToListAsync(),
            Medications = await _db.Medications.OrderBy(m => m.NameEn).ToListAsync(),
            RecentInvoices = await _db.BillingInvoices.Include(b => b.Patient).OrderByDescending(b => b.CreatedAt).Take(25).ToListAsync(),
            LabTests = await _db.LabTests.OrderBy(t => t.NameEn).ToListAsync()
        };

        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RegisterDoctor(RegisterDoctorInput input)
    {
        if (!await _permissions.IsGrantedAsync(UserRole.OperationsAdmin, "ManageDoctorsAndSchedules"))
            return RedirectToAction("AccessDenied", "Account");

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
            _db.DoctorSchedules.Add(new DoctorSchedule { DoctorId = doctor.Id, DayOfWeek = day, StartTime = "08:30", EndTime = "17:00", SlotDurationMinutes = 30, IsWorkingDay = true });
        }

        if (!string.IsNullOrWhiteSpace(input.LoginEmail) && !string.IsNullOrWhiteSpace(input.LoginPassword))
        {
            if (!AuthService.IsStrongPassword(input.LoginPassword))
            {
                TempData["Error"] = _loc.IsAmharic
                    ? "ዶክተሩ ተመዝግቧል፣ ግን የይለፍ ቃሉ ጠንካራ አይደለም (ቢያንስ 8 ፊደል፣ ትልቅ/ትንሽ እና ቁጥር)።"
                    : "Doctor created, but login password is too weak (min 8 chars, upper, lower, digit).";
                await _db.SaveChangesAsync();
                return RedirectToAction(nameof(Index));
            }

            var email = input.LoginEmail.Trim().ToLowerInvariant();
            if (!await _db.AppUsers.AnyAsync(u => u.Email.ToLower() == email))
            {
                var docUser = new AppUser
                {
                    FullName = doctor.FullNameEn,
                    Email = email,
                    PhoneNumber = string.IsNullOrWhiteSpace(input.PhoneNumber) ? "" : input.PhoneNumber.Trim(),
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
        if (!await _permissions.IsGrantedAsync(UserRole.OperationsAdmin, "ManageDoctorsAndSchedules"))
            return RedirectToAction("AccessDenied", "Account");

        var doc = await _db.Doctors.FindAsync(doctorId);
        if (doc == null) { TempData["Error"] = _loc["DoctorUnavailable"]; return RedirectToAction(nameof(Index)); }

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
        if (!await _permissions.IsGrantedAsync(UserRole.OperationsAdmin, "ManageDoctorsAndSchedules"))
            return RedirectToAction("AccessDenied", "Account");

        var doc = await _db.Doctors.FindAsync(doctorId);
        if (doc == null) { TempData["Error"] = _loc["DoctorUnavailable"]; return RedirectToAction(nameof(Index)); }

        var today = HospitalClock.Today;
        doc.IsOnLeave = onLeave;
        doc.LeaveStartDate = onLeave ? (leaveStartDate ?? today) : null;
        doc.LeaveEndDate = onLeave ? (leaveEndDate ?? today.AddDays(3)) : null;
        doc.LeaveReason = onLeave ? leaveReason?.Trim() : null;
        doc.IsAvailable = !onLeave && doc.IsActive;
        await _db.SaveChangesAsync();

        // Notify patients who already have booked appointments during the leave window!
        if (onLeave && doc.LeaveStartDate.HasValue && doc.LeaveEndDate.HasValue)
        {
            var impacted = await _db.Appointments
                .Where(a => a.DoctorId == doc.Id && a.Status == AppointmentStatus.Booked &&
                            a.AppointmentDate >= doc.LeaveStartDate.Value && a.AppointmentDate <= doc.LeaveEndDate.Value)
                .ToListAsync();

            foreach (var apt in impacted)
            {
                var pUser = await _db.AppUsers.FirstOrDefaultAsync(u => u.Role == UserRole.Patient && u.PatientId == apt.PatientId);
                _db.Notifications.Add(new NotificationRecord
                {
                    TitleEn = $"Appointment Notice: {apt.ReferenceCode}",
                    TitleAm = $"የቀጠሮ ማሳወቂያ: {apt.ReferenceCode}",
                    MessageEn = $"{doc.FullNameEn} will be on leave on {apt.AppointmentDate:yyyy-MM-dd}. Please reschedule your appointment.",
                    MessageAm = $"{doc.FullNameAm} በ{apt.AppointmentDate:yyyy-MM-dd} በፈቃድ ላይ ስለሚሆኑ እባክዎ ቀጠሮዎን ያስተካክሉ።",
                    IsBroadcast = false,
                    TargetRole = UserRole.Patient,
                    TargetUserId = pUser?.Id,
                    Channel = "Event:doctorOnLeave",
                    SentBy = Actor
                });
            }
            if (impacted.Count > 0) await _db.SaveChangesAsync();
        }

        await _emitter.EmitDoctorEventAsync(new DoctorLifecycleEventArgs
        {
            EventName = onLeave ? "doctorOnLeave" : "scheduleUpdated",
            DoctorId = doc.Id,
            DoctorNameEn = doc.FullNameEn,
            DoctorNameAm = doc.FullNameAm,
            DetailsEn = onLeave ? $"{doc.FullNameEn} set on leave ({doc.LeaveStartDate:yyyy-MM-dd} to {doc.LeaveEndDate:yyyy-MM-dd})." : $"{doc.FullNameEn} returned from leave.",
            DetailsAm = onLeave ? $"{doc.FullNameAm} በእረፍት/ፈቃድ ላይ ተመድበዋል።" : $"{doc.FullNameAm} ከፈቃድ ተመልሰዋል።",
            TriggeredBy = Actor
        });

        TempData["Success"] = _loc["DoctorLeaveUpdatedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeactivateDoctor(int doctorId)
    {
        if (!await _permissions.IsGrantedAsync(UserRole.OperationsAdmin, "ManageDoctorsAndSchedules"))
            return RedirectToAction("AccessDenied", "Account");

        var doc = await _db.Doctors.FindAsync(doctorId);
        if (doc == null) { TempData["Error"] = _loc["DoctorUnavailable"]; return RedirectToAction(nameof(Index)); }

        doc.IsActive = !doc.IsActive;
        doc.IsAvailable = doc.IsActive && !doc.IsOnLeave;

        var upcomingCount = 0;
        if (!doc.IsActive)
        {
            var today = HospitalClock.Today;
            var upcoming = await _db.Appointments.Where(a => a.DoctorId == doc.Id && a.Status == AppointmentStatus.Booked && a.AppointmentDate >= today).ToListAsync();
            upcomingCount = upcoming.Count;
            foreach (var apt in upcoming)
            {
                var pUser = await _db.AppUsers.FirstOrDefaultAsync(u => u.Role == UserRole.Patient && u.PatientId == apt.PatientId);
                _db.Notifications.Add(new NotificationRecord
                {
                    TitleEn = $"Doctor Unavailable: {apt.ReferenceCode}",
                    TitleAm = $"ሐኪሙ አይገኙም: {apt.ReferenceCode}",
                    MessageEn = $"{doc.FullNameEn} is temporarily unavailable. Please reschedule your appointment on {apt.AppointmentDate:yyyy-MM-dd}.",
                    MessageAm = $"{doc.FullNameAm} ለጊዜው አይገኙም። እባክዎ የ{apt.AppointmentDate:yyyy-MM-dd} ቀጠሮዎን ያስተካክሉ።",
                    IsBroadcast = false,
                    TargetRole = UserRole.Patient,
                    TargetUserId = pUser?.Id,
                    Channel = "Event:doctorDeleted",
                    SentBy = Actor
                });
            }
        }
        await _db.SaveChangesAsync();

        await _emitter.EmitDoctorEventAsync(new DoctorLifecycleEventArgs
        {
            EventName = doc.IsActive ? "doctorAdded" : "doctorDeleted",
            DoctorId = doc.Id,
            DoctorNameEn = doc.FullNameEn,
            DoctorNameAm = doc.FullNameAm,
            DetailsEn = doc.IsActive ? $"{doc.FullNameEn} reactivated." : $"{doc.FullNameEn} deactivated ({upcomingCount} upcoming appointment(s) notified).",
            DetailsAm = doc.IsActive ? $"{doc.FullNameAm} እንደገና ነቅተዋል።" : $"{doc.FullNameAm} ከንቁ አገልግሎት ታግደዋል።",
            TriggeredBy = Actor
        });

        TempData["Success"] = doc.IsActive ? _loc["DoctorActivatedSuccess"] : _loc["DoctorDeactivatedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApproveReferral(int referralId, string? reviewNotes)
    {
        if (!await _permissions.IsGrantedAsync(UserRole.OperationsAdmin, "ApproveReferrals"))
            return RedirectToAction("AccessDenied", "Account");

        var referral = await _db.Referrals.Include(r => r.Patient).Include(r => r.FromDoctor).Include(r => r.ToDoctor).FirstOrDefaultAsync(r => r.Id == referralId);
        if (referral == null) { TempData["Error"] = _loc["InvalidInputError"]; return RedirectToAction(nameof(Index)); }

        referral.Status = ReferralStatus.Approved;
        referral.ReviewedAt = DateTime.UtcNow;
        referral.ReviewedBy = Actor;
        referral.ReviewNotes = reviewNotes?.Trim();
        await _db.SaveChangesAsync();

        await _emitter.EmitReferralReviewedAsync(new ReferralEventArgs
        {
            EventName = "referralApproved", ReferralId = referral.Id, ReferenceCode = referral.ReferenceCode, ReferralType = referral.ReferralType,
            PatientId = referral.PatientId, PatientName = referral.Patient?.FullName ?? "Patient", PatientEmail = referral.Patient?.Email, PatientPhone = referral.Patient?.PhoneNumber ?? "",
            FromDoctorId = referral.FromDoctorId, FromDoctorNameEn = referral.FromDoctor?.FullNameEn ?? "", FromDoctorNameAm = referral.FromDoctor?.FullNameAm ?? "",
            ToDoctorId = referral.ToDoctorId, ToDoctorNameEn = referral.ToDoctor?.FullNameEn, ToDoctorNameAm = referral.ToDoctor?.FullNameAm,
            TargetFacilityOrSpecialty = referral.TargetFacilityOrSpecialty, Reason = referral.Reason, TriggeredBy = Actor, OccurredAt = DateTime.UtcNow
        });

        TempData["Success"] = _loc["ReferralApprovedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelReferral(int referralId, string? reviewNotes)
    {
        if (!await _permissions.IsGrantedAsync(UserRole.OperationsAdmin, "ApproveReferrals"))
            return RedirectToAction("AccessDenied", "Account");

        var referral = await _db.Referrals.Include(r => r.Patient).Include(r => r.FromDoctor).Include(r => r.ToDoctor).FirstOrDefaultAsync(r => r.Id == referralId);
        if (referral == null) { TempData["Error"] = _loc["InvalidInputError"]; return RedirectToAction(nameof(Index)); }

        referral.Status = ReferralStatus.Cancelled;
        referral.ReviewedAt = DateTime.UtcNow;
        referral.ReviewedBy = Actor;
        referral.ReviewNotes = reviewNotes?.Trim();
        await _db.SaveChangesAsync();

        await _emitter.EmitReferralReviewedAsync(new ReferralEventArgs
        {
            EventName = "referralCancelled", ReferralId = referral.Id, ReferenceCode = referral.ReferenceCode, ReferralType = referral.ReferralType,
            PatientId = referral.PatientId, PatientName = referral.Patient?.FullName ?? "Patient", PatientEmail = referral.Patient?.Email, PatientPhone = referral.Patient?.PhoneNumber ?? "",
            FromDoctorId = referral.FromDoctorId, FromDoctorNameEn = referral.FromDoctor?.FullNameEn ?? "", FromDoctorNameAm = referral.FromDoctor?.FullNameAm ?? "",
            ToDoctorId = referral.ToDoctorId, ToDoctorNameEn = referral.ToDoctor?.FullNameEn, ToDoctorNameAm = referral.ToDoctor?.FullNameAm,
            TargetFacilityOrSpecialty = referral.TargetFacilityOrSpecialty, Reason = referral.Reason, TriggeredBy = Actor, OccurredAt = DateTime.UtcNow
        });

        TempData["Success"] = _loc["ReferralCancelledSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> DownloadReceivedReport(int deliveryId)
    {
        var delivery = await _db.ReportDeliveries.FirstOrDefaultAsync(rd => rd.Id == deliveryId && rd.RecipientRole == UserRole.OperationsAdmin);
        if (delivery == null || string.IsNullOrEmpty(delivery.ContentCsv)) { TempData["Error"] = _loc["ReportNotReadyError"]; return RedirectToAction(nameof(Index)); }
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(delivery.ContentCsv)).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"OpsReport_{delivery.SystemReportId}_{HospitalClock.Today:yyyyMMdd}.csv");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateAppointment(BookAppointmentInput input)
    {
        if (!ModelState.IsValid) { TempData["Error"] = _loc["InvalidInputError"]; return RedirectToAction(nameof(Index)); }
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
        if (apt == null) { TempData["Error"] = _loc["InvalidInputError"]; return RedirectToAction(nameof(Index)); }

        // Prevent illegal state jump (e.g. Booked -> Completed bypassing check-in & consultation)
        var allowed = (apt.Status, status) switch
        {
            (AppointmentStatus.Booked, AppointmentStatus.Cancelled) => true,
            (AppointmentStatus.Booked, AppointmentStatus.NoShow) => true,
            (AppointmentStatus.Booked, AppointmentStatus.CheckedIn) => true,
            (AppointmentStatus.CheckedIn, AppointmentStatus.Completed) => true,
            (AppointmentStatus.CheckedIn, AppointmentStatus.NoShow) => true,
            (AppointmentStatus.CheckedIn, AppointmentStatus.Cancelled) => true,
            _ => apt.Status == status
        };

        if (!allowed)
        {
            TempData["Error"] = _loc.IsAmharic
                ? $"ከ {apt.Status} ወደ {status} በቀጥታ መቀየር አይቻልም።"
                : $"Invalid status transition from {apt.Status} to {status}.";
            return RedirectToAction(nameof(Index));
        }

        apt.Status = status;
        _db.EventLogs.Add(new EventLog { EventType = "AppointmentStatusUpdated", EntityName = nameof(Appointment), EntityId = apt.Id, DescriptionEn = $"Appointment {apt.ReferenceCode} status changed to {status}.", DescriptionAm = $"የቀጠሮ {apt.ReferenceCode} ሁኔታ ወደ {status} ተቀይሯል።", TriggeredBy = Actor });
        await _db.SaveChangesAsync();

        TempData["Success"] = _loc["AppointmentStatusUpdatedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CallNextPatient(int doctorId, bool completeCurrent = false)
    {
        var (ok, key, ticket) = await _queueService.CallNextPatientAsync(doctorId, completeCurrent);
        TempData[ok ? "Success" : "Error"] = ok && ticket != null ? $"{ticket.TicketNumber} -> {ticket.RoomNumber}" : _loc[key];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddPatientToQueue(WalkInInput input, bool insuranceVerified = false)
    {
        if (!ModelState.IsValid) { TempData["Error"] = _loc["InvalidInputError"]; return RedirectToAction(nameof(Index)); }
        var (ok, key, ticket) = await _queueService.IssueWalkInTicketAsync(input, _loc.CurrentLang, insuranceVerified);
        TempData[ok ? "Success" : "Error"] = ok && ticket != null ? $"{_loc["WalkInSuccess"]} ({ticket.TicketNumber})" : _loc[key];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetPatientPriority(int ticketId, PriorityLevel priority)
    {
        var ticket = await _db.QueueTickets.Include(q => q.Department).FirstOrDefaultAsync(q => q.Id == ticketId);
        if (ticket == null) { TempData["Error"] = _loc["InvalidInputError"]; return RedirectToAction(nameof(Index)); }

        ticket.Priority = priority;
        ticket.ConcurrencyToken = Guid.NewGuid();
        _db.EventLogs.Add(new EventLog { EventType = "TicketPriorityChanged", EntityName = nameof(QueueTicket), EntityId = ticket.Id, DescriptionEn = $"Ticket {ticket.TicketNumber} priority changed to {priority}.", DescriptionAm = $"የትኬት {ticket.TicketNumber} ቅድሚያ ወደ {priority} ተቀይሯል።", TriggeredBy = Actor });
        await _db.SaveChangesAsync();

        await _hub.Clients.Groups(QueueHub.PublicDisplayGroup, "role-Doctor", "role-Receptionist", "role-OperationsAdmin")
            .SendAsync("ReceiveQueueUpdate", new { eventType = "TicketPriorityChanged", ticketNumber = ticket.TicketNumber, messageEn = $"Ticket {ticket.TicketNumber} priority updated to {priority}.", messageAm = $"የትኬት {ticket.TicketNumber} ቅድሚያ ወደ {priority} ተቀይሯል።" });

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
        if (!await _permissions.IsGrantedAsync(UserRole.OperationsAdmin, "ManageAppointmentsAndQueue"))
            return RedirectToAction("AccessDenied", "Account");

        var today = HospitalClock.Today;
        var query = _db.QueueTickets.Include(q => q.Appointment).Where(q => q.VisitDate == today && (q.Status == QueueStatus.Waiting || q.Status == QueueStatus.Called));
        if (doctorId.HasValue && doctorId.Value > 0)
            query = query.Where(q => q.DoctorId == doctorId.Value);

        var tickets = await query.ToListAsync();
        foreach (var t in tickets)
        {
            t.Status = QueueStatus.Cancelled;
            t.CompletedAt = DateTime.UtcNow;
            t.ConcurrencyToken = Guid.NewGuid();
            if (t.Appointment != null)
                t.Appointment.Status = AppointmentStatus.Cancelled;

            var pUser = await _db.AppUsers.FirstOrDefaultAsync(u => u.Role == UserRole.Patient && u.PatientId == t.PatientId);
            _db.Notifications.Add(new NotificationRecord
            {
                TitleEn = $"Queue Ticket Cancelled: {t.TicketNumber}",
                TitleAm = $"የወረፋ ትኬት ተሰርዟል: {t.TicketNumber}",
                MessageEn = "Today's queue was cleared by hospital operations. Please contact reception for assistance.",
                MessageAm = "የዛሬው ወረፋ በአስተዳደር ተሰርዟል። እባክዎ ሪሴፕሽንን ያነጋግሩ።",
                IsBroadcast = false,
                TargetRole = UserRole.Patient,
                TargetUserId = pUser?.Id,
                Channel = "Event:queueCleared",
                SentBy = Actor
            });
        }

        _db.EventLogs.Add(new EventLog { EventType = "QueueCleared", EntityName = nameof(QueueTicket), DescriptionEn = $"Cleared {tickets.Count} queue ticket(s) and linked appointments.", DescriptionAm = $"{tickets.Count} የወረፋ ትኬቶች እና የተያያዙ ቀጠሮዎች ተሰርዘዋል።", TriggeredBy = Actor });
        await _db.SaveChangesAsync();

        await _hub.Clients.Groups(QueueHub.PublicDisplayGroup, "role-Doctor", "role-Receptionist", "role-OperationsAdmin")
            .SendAsync("ReceiveQueueUpdate", new { eventType = "QueueCleared", messageEn = $"Queue cleared ({tickets.Count} tickets).", messageAm = $"ወረፋው ጸድቷል ({tickets.Count} ትኬቶች)።" });

        TempData["Success"] = _loc["QueueClearedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddHoliday(DateOnly holidayDate, string nameEn, string nameAm, bool isRecurring = false)
    {
        if (string.IsNullOrWhiteSpace(nameEn) || string.IsNullOrWhiteSpace(nameAm)) { TempData["Error"] = _loc["InvalidInputError"]; return RedirectToAction(nameof(Index)); }

        var holiday = new Holiday { HolidayDate = holidayDate, NameEn = nameEn.Trim(), NameAm = nameAm.Trim(), IsRecurring = isRecurring, CreatedBy = Actor };
        _db.Holidays.Add(holiday);

        var impacted = await _db.Appointments.Where(a => a.AppointmentDate == holidayDate && a.Status == AppointmentStatus.Booked).ToListAsync();
        foreach (var apt in impacted)
        {
            var pUser = await _db.AppUsers.FirstOrDefaultAsync(u => u.Role == UserRole.Patient && u.PatientId == apt.PatientId);
            _db.Notifications.Add(new NotificationRecord
            {
                TitleEn = $"Holiday Notice: {apt.ReferenceCode}",
                TitleAm = $"የበዓል ማሳወቂያ: {apt.ReferenceCode}",
                MessageEn = $"Hospital closed on {holidayDate:yyyy-MM-dd} ({holiday.NameEn}). Please reschedule your appointment.",
                MessageAm = $"ሆስፒታሉ በ{holidayDate:yyyy-MM-dd} ({holiday.NameAm}) ዝግ ስለሆነ እባክዎ ቀጠሮዎን ያስተካክሉ።",
                IsBroadcast = false,
                TargetRole = UserRole.Patient,
                TargetUserId = pUser?.Id,
                Channel = "Event:holidayAdded",
                SentBy = Actor
            });
        }

        _db.EventLogs.Add(new EventLog { EventType = "HolidayAdded", EntityName = nameof(Holiday), DescriptionEn = $"Holiday added: {holiday.NameEn} on {holiday.HolidayDate:yyyy-MM-dd} ({impacted.Count} booked notified).", DescriptionAm = $"በዓል/የዝግ ቀን ተጨምሯል: {holiday.NameAm} ({holiday.HolidayDate:yyyy-MM-dd})።", TriggeredBy = Actor });
        await _db.SaveChangesAsync();

        await _hub.Clients.Group(QueueHub.AuthenticatedGroup).SendAsync("ReceiveQueueUpdate", new { eventType = "HolidayAdded", messageEn = $"Hospital holiday scheduled: {holiday.NameEn} ({holiday.HolidayDate:yyyy-MM-dd})", messageAm = $"የሆስፒታል በዓል ተጨምሯል: {holiday.NameAm}" });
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
            await _hub.Clients.Group(QueueHub.AuthenticatedGroup).SendAsync("ReceiveQueueUpdate", new { eventType = "HolidayDeleted" });
            TempData["Success"] = _loc["HolidayDeletedSuccess"];
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveMedication(int? id, string code, string nameEn, string nameAm, string unit, decimal unitPrice, int stockQuantity, int reorderLevel = 15, bool isActive = true, string? batchNumber = null, DateOnly? expiryDate = null)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(nameEn) || unitPrice <= 0) { TempData["Error"] = _loc["InvalidInputError"]; return RedirectToAction(nameof(Index)); }

        Medication? med = id.HasValue && id.Value > 0 ? await _db.Medications.FindAsync(id.Value) : null;
        var previousStock = med?.StockQuantity ?? 0;
        if (med == null)
        {
            var normalizedCode = code.Trim().ToUpperInvariant();
            med = await _db.Medications.FirstOrDefaultAsync(m => m.Code == normalizedCode);
            if (med == null)
            {
                med = new Medication { Code = normalizedCode };
                _db.Medications.Add(med);
            }
            else
            {
                previousStock = med.StockQuantity;
            }
        }

        med.NameEn = nameEn.Trim();
        med.NameAm = string.IsNullOrWhiteSpace(nameAm) ? nameEn.Trim() : nameAm.Trim();
        med.Unit = string.IsNullOrWhiteSpace(unit) ? "Pack" : unit.Trim();
        med.UnitPrice = unitPrice;
        med.StockQuantity = Math.Max(0, stockQuantity);
        med.ReorderLevel = Math.Max(1, reorderLevel);
        med.IsActive = isActive;
        if (!string.IsNullOrWhiteSpace(batchNumber)) med.BatchNumber = batchNumber.Trim();
        if (expiryDate.HasValue) med.ExpiryDate = expiryDate.Value;
        med.UpdatedAt = DateTime.UtcNow;
        med.ConcurrencyToken = Guid.NewGuid();
        await _db.SaveChangesAsync();

        var delta = med.StockQuantity - previousStock;
        if (delta != 0)
        {
            _db.StockMovements.Add(new StockMovement
            {
                MedicationId = med.Id,
                QuantityDelta = delta,
                StockAfter = med.StockQuantity,
                Reason = "AdminAdjustment",
                BatchNumber = med.BatchNumber,
                ExpiryDate = med.ExpiryDate,
                Notes = "Updated via OperationsAdmin catalog",
                PerformedBy = Actor
            });
        }

        _db.EventLogs.Add(new EventLog { EventType = "medicationStockUpdated", EntityName = nameof(Medication), DescriptionEn = $"Medication {med.NameEn} ({med.Code}) updated: Price={med.UnitPrice:0.00} ETB, Stock={med.StockQuantity}.", DescriptionAm = $"መድኃኒት {med.NameAm} ({med.Code}) ተዘምኗል: ዋጋ={med.UnitPrice:0.00} ብር፣ ክምችት={med.StockQuantity}።", TriggeredBy = Actor });
        await _db.SaveChangesAsync();

        await _hub.Clients.Groups("role-Pharmacist", "role-Doctor", "role-OperationsAdmin").SendAsync("ReceiveQueueUpdate", new { eventType = "medicationStockUpdated", messageEn = $"Pharmacy catalog updated: {med.NameEn} (Stock: {med.StockQuantity})", messageAm = $"የፋርማሲ መድኃኒት ተዘምኗል: {med.NameAm} (ክምችት: {med.StockQuantity})" });
        TempData["Success"] = _loc["MedicationSavedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveLabTest(int? id, string code, string nameEn, string nameAm, string category, string? defaultReferenceRange, decimal price, bool isActive = true)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(nameEn) || price < 0)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var test = id.HasValue && id.Value > 0 ? await _db.LabTests.FindAsync(id.Value) : null;
        if (test == null)
        {
            var norm = code.Trim().ToUpperInvariant();
            test = await _db.LabTests.FirstOrDefaultAsync(t => t.Code == norm);
            if (test == null)
            {
                test = new LabTest { Code = norm };
                _db.LabTests.Add(test);
            }
        }

        test.NameEn = nameEn.Trim();
        test.NameAm = string.IsNullOrWhiteSpace(nameAm) ? nameEn.Trim() : nameAm.Trim();
        test.Category = string.IsNullOrWhiteSpace(category) ? "Laboratory" : category.Trim();
        test.DefaultReferenceRange = defaultReferenceRange?.Trim();
        test.Price = price;
        test.IsActive = isActive;
        test.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        TempData["Success"] = _loc.IsAmharic ? "የላብራቶሪ ምርመራ ዝርዝር ተዘምኗል።" : "Lab test catalog saved.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddDepartment(string code, string nameEn, string nameAm, string? descriptionEn, string? descriptionAm)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(nameEn) || string.IsNullOrWhiteSpace(nameAm)) { TempData["Error"] = _loc["InvalidInputError"]; return RedirectToAction(nameof(Index)); }

        var normCode = code.Trim().ToUpperInvariant();
        if (await _db.Departments.AnyAsync(d => d.Code == normCode)) { TempData["Error"] = _loc["InvalidInputError"]; return RedirectToAction(nameof(Index)); }

        var dept = new Department { Code = normCode, NameEn = nameEn.Trim(), NameAm = nameAm.Trim(), DescriptionEn = (descriptionEn ?? "").Trim(), DescriptionAm = (descriptionAm ?? "").Trim() };
        _db.Departments.Add(dept);
        _db.EventLogs.Add(new EventLog { EventType = "DepartmentAdded", EntityName = nameof(Department), DescriptionEn = $"Department {dept.NameEn} ({dept.Code}) added.", DescriptionAm = $"የህክምና ክፍል {dept.NameAm} ({dept.Code}) ተጨምሯል።", TriggeredBy = Actor });
        await _db.SaveChangesAsync();

        await _hub.Clients.Group(QueueHub.AuthenticatedGroup).SendAsync("ReceiveQueueUpdate", new { eventType = "DepartmentAdded", messageEn = $"New department added: {dept.NameEn}", messageAm = $"አዲስ የህክምና ክፍል ተጨምሯል: {dept.NameAm}" });
        TempData["Success"] = _loc["DepartmentAddedSuccess"];
        return RedirectToAction(nameof(Index));
    }
}
