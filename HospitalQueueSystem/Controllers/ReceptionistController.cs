using System.Security.Claims;
using HospitalQueueSystem.Data;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Controllers;

[Authorize(Roles = "Receptionist")]
public class ReceptionistController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly AppointmentService _appointmentService;
    private readonly QueueService _queueService;
    private readonly PermissionService _permissions;
    private readonly LocalizationService _loc;

    public ReceptionistController(
        ApplicationDbContext db,
        AppointmentService appointmentService,
        QueueService queueService,
        PermissionService permissions,
        LocalizationService loc)
    {
        _db = db;
        _appointmentService = appointmentService;
        _queueService = queueService;
        _permissions = permissions;
        _loc = loc;
    }

    private string Actor => User.FindFirstValue(ClaimTypes.Email) ?? "Receptionist";

    public async Task<IActionResult> Index(string? search = null)
    {
        if (!await _permissions.IsGrantedAsync(UserRole.Receptionist, "CheckInAndWalkIn"))
            return RedirectToAction("AccessDenied", "Account");

        var today = HospitalClock.Today;

        var pendingQuery = _db.Appointments
            .Include(a => a.Patient).Include(a => a.Doctor).Include(a => a.Department)
            .Where(a => a.AppointmentDate == today && a.Status == AppointmentStatus.Booked);

        var activeQuery = _db.QueueTickets
            .Include(q => q.Patient).Include(q => q.Doctor).Include(q => q.Department)
            .Where(q => q.VisitDate == today &&
                        (q.Status == QueueStatus.Waiting || q.Status == QueueStatus.Called || q.Status == QueueStatus.InConsultation || q.Status == QueueStatus.AwaitingPayment || q.Status == QueueStatus.AtLaboratory));

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLower();
            pendingQuery = pendingQuery.Where(a => a.ReferenceCode.ToLower().Contains(s) || (a.Patient != null && (a.Patient.FullName.ToLower().Contains(s) || a.Patient.PhoneNumber.Contains(s))));
            activeQuery = activeQuery.Where(q => q.TicketNumber.ToLower().Contains(s) || (q.Patient != null && (q.Patient.FullName.ToLower().Contains(s) || q.Patient.PhoneNumber.Contains(s))));
        }

        var vm = new ReceptionistViewModel
        {
            Departments = await _db.Departments.OrderBy(d => d.NameEn).ToListAsync(),
            Doctors = await _db.Doctors.Include(d => d.Department).Where(d => d.IsActive && d.IsAvailable && !d.IsOnLeave).ToListAsync(),
            PendingCheckIns = await pendingQuery.OrderBy(a => a.TimeSlot).ToListAsync(),
            ActiveQueue = await activeQuery.OrderByDescending(q => q.Priority).ThenBy(q => q.JoinedAt).ToListAsync()
        };

        ViewBag.Search = search;
        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CheckIn(int appointmentId, PriorityLevel priority = PriorityLevel.Normal, bool insuranceVerified = false)
    {
        if (!await _permissions.IsGrantedAsync(UserRole.Receptionist, "CheckInAndWalkIn"))
            return RedirectToAction("AccessDenied", "Account");

        var (ok, ticket, errorKey) = await _appointmentService.CheckInAppointmentAsync(appointmentId, priority, insuranceVerified);
        TempData[ok ? "Success" : "Error"] = ok && ticket != null
            ? $"{_loc["CheckInSuccess"]} ({ticket.TicketNumber})"
            : (errorKey == "CheckInWrongDateError"
                ? (_loc.IsAmharic ? "የዛሬ ቀጠሮ ብቻ Check-In ማድረግ ይቻላል።" : "Only today's appointments can be checked in.")
                : _loc["InvalidInputError"]);

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> VerifyInsurance(int ticketId, string? insuranceProvider, string? policyNumber)
    {
        var ticket = await _db.QueueTickets.Include(q => q.Patient).FirstOrDefaultAsync(q => q.Id == ticketId);
        if (ticket == null || ticket.Patient == null)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        ticket.Patient.InsuranceProvider = insuranceProvider?.Trim();
        ticket.Patient.InsurancePolicyNumber = policyNumber?.Trim();
        ticket.Patient.IsInsuranceVerified = true;
        ticket.CoverageType = CoverageType.FreeInsurance;
        ticket.PaymentStatus = QueuePaymentStatus.NotRequired;
        ticket.IsInsuranceVerifiedByStaff = true;
        ticket.ConcurrencyToken = Guid.NewGuid();

        _db.EventLogs.Add(new EventLog
        {
            EventType = "InsuranceVerified",
            EntityName = nameof(QueueTicket),
            EntityId = ticket.Id,
            DescriptionEn = $"Insurance verified for {ticket.Patient.FullName} (Policy: {ticket.Patient.InsurancePolicyNumber}).",
            DescriptionAm = $"የ{ticket.Patient.FullName} የጤና መድህን ተረጋግጧል (ቁጥር: {ticket.Patient.InsurancePolicyNumber})።",
            TriggeredBy = Actor
        });
        await _db.SaveChangesAsync();

        TempData["Success"] = _loc.IsAmharic ? "የጤና መድህን በተሳካ ሁኔታ ተረጋግጧል።" : "Insurance verified successfully.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RecordVitals(int ticketId, string? bloodPressure, decimal? temperatureC, int? pulseBpm, int? spO2, decimal? weightKg, PriorityLevel? priority)
    {
        var ticket = await _db.QueueTickets.FindAsync(ticketId);
        if (ticket == null)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        ticket.BloodPressure = bloodPressure?.Trim();
        ticket.TemperatureC = temperatureC;
        ticket.PulseBpm = pulseBpm;
        ticket.SpO2 = spO2;
        ticket.WeightKg = weightKg;
        if (priority.HasValue) ticket.Priority = priority.Value;
        ticket.ConcurrencyToken = Guid.NewGuid();
        await _db.SaveChangesAsync();

        TempData["Success"] = _loc.IsAmharic ? "የታካሚ ቪታልስ መረጃ ተመዝግቧል።" : "Vital signs recorded successfully.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WalkIn([Bind(Prefix = "WalkIn")] WalkInInput input, bool insuranceVerified = false)
    {
        if (!await _permissions.IsGrantedAsync(UserRole.Receptionist, "CheckInAndWalkIn"))
            return RedirectToAction("AccessDenied", "Account");

        if (!ModelState.IsValid)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var (ok, errorKey, ticket) = await _queueService.IssueWalkInTicketAsync(input, _loc.CurrentLang, insuranceVerified);
        TempData[ok ? "Success" : "Error"] = ok && ticket != null
            ? $"{_loc["WalkInSuccess"]} ({ticket.TicketNumber})"
            : errorKey switch
            {
                "WalkInsDisabledError" => _loc.IsAmharic ? "ያለ ቀጠሮ መግባት (Walk-In) ለጊዜው ተዘግቷል።" : "Walk-in tickets are currently disabled by system settings.",
                "DoctorQueueFullError" => _loc.IsAmharic ? "የሐኪሙ የዕለቱ ወረፋ ሞልቷል።" : "Doctor's daily queue limit has been reached.",
                _ => _loc[errorKey]
            };

        return RedirectToAction(nameof(Index));
    }
}
