using System.Security.Claims;
using HospitalQueueSystem.Data;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Controllers;

[Authorize(Roles = "Patient")]
public class PatientController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly AppointmentService _appointmentService;
    private readonly QueueService _queueService;
    private readonly PermissionService _permissions;
    private readonly LocalizationService _loc;

    public PatientController(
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

    private async Task<(int? PatientId, int UserId, string? Email, string? Phone)> ResolveCurrentPatientAsync()
    {
        int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId);
        var email = User.FindFirstValue(ClaimTypes.Email);
        var phone = User.FindFirstValue("PhoneNumber");

        if (int.TryParse(User.FindFirstValue("PatientId"), out var pid) && pid > 0)
            return (pid, userId, email, phone);

        var patient = await _db.Patients.FirstOrDefaultAsync(p =>
            !string.IsNullOrEmpty(email) && p.Email == email);

        return (patient?.Id, userId, email, phone);
    }

    public async Task<IActionResult> Index()
    {
        if (!await _permissions.IsGrantedAsync(UserRole.Patient, "BookAndTrackQueue"))
            return RedirectToAction("AccessDenied", "Account");

        var (patientId, userId, email, phone) = await ResolveCurrentPatientAsync();
        var today = HospitalClock.Today;

        var patientProfile = patientId.HasValue ? await _db.Patients.FindAsync(patientId.Value) : null;

        var appointments = patientId.HasValue
            ? await _db.Appointments
                .Include(a => a.Patient).Include(a => a.Doctor).Include(a => a.Department)
                .Where(a => a.PatientId == patientId.Value)
                .OrderByDescending(a => a.AppointmentDate).ThenBy(a => a.TimeSlot)
                .Take(30).ToListAsync()
            : new List<Appointment>();

        var tickets = patientId.HasValue
            ? await _db.QueueTickets
                .Include(q => q.Patient).Include(q => q.Doctor).Include(q => q.Department)
                .Where(q => q.PatientId == patientId.Value && q.VisitDate == today &&
                            (q.Status == QueueStatus.Waiting || q.Status == QueueStatus.Called || q.Status == QueueStatus.InConsultation || q.Status == QueueStatus.AwaitingPayment || q.Status == QueueStatus.AtLaboratory))
                .OrderByDescending(q => q.Priority).ThenBy(q => q.JoinedAt)
                .ToListAsync()
            : new List<QueueTicket>();

        var pastVisits = patientId.HasValue
            ? await _db.QueueTickets
                .Include(q => q.Doctor).Include(q => q.Department)
                .Where(q => q.PatientId == patientId.Value && q.Status == QueueStatus.Completed)
                .OrderByDescending(q => q.CompletedAt)
                .Take(25).ToListAsync()
            : new List<QueueTicket>();

        var labOrders = patientId.HasValue
            ? await _db.LabOrders
                .Include(l => l.Doctor)
                .Where(l => l.PatientId == patientId.Value)
                .OrderByDescending(l => l.CreatedAt)
                .Take(25).ToListAsync()
            : new List<LabOrder>();

        var aheadMap = new Dictionary<int, int>();
        foreach (var t in tickets)
            aheadMap[t.Id] = await _queueService.GetPatientsAheadCountAsync(t);
        ViewBag.AheadMap = aheadMap;

        var referrals = patientId.HasValue
            ? await _db.Referrals
                .Include(r => r.FromDoctor).Include(r => r.ToDoctor)
                .Where(r => r.PatientId == patientId.Value)
                .OrderByDescending(r => r.CreatedAt)
                .Take(20).ToListAsync()
            : new List<Referral>();

        var notifications = await _db.Notifications
            .Where(n =>
                (n.IsBroadcast && (n.TargetRole == null || n.TargetRole == UserRole.Patient)) ||
                (n.TargetUserId.HasValue && n.TargetUserId == userId) ||
                (!n.IsBroadcast && n.TargetUserId == null && !string.IsNullOrEmpty(email) && n.TargetUserEmail == email))
            .OrderByDescending(n => n.SentAt)
            .Take(20).ToListAsync();

        var prescriptions = patientId.HasValue
            ? await _db.Prescriptions
                .Include(p => p.Doctor).Include(p => p.Medication)
                .Where(p => p.PatientId == patientId.Value)
                .OrderByDescending(p => p.CreatedAt)
                .Take(20).ToListAsync()
            : new List<Prescription>();

        var invoices = patientId.HasValue
            ? await _db.BillingInvoices
                .Where(b => b.PatientId == patientId.Value)
                .OrderByDescending(b => b.CreatedAt)
                .Take(20).ToListAsync()
            : new List<BillingInvoice>();

        var vm = new PatientPortalViewModel
        {
            PatientProfile = patientProfile,
            Departments = await _db.Departments.OrderBy(d => d.NameEn).ToListAsync(),
            Doctors = await _db.Doctors.Include(d => d.Department).Where(d => d.IsActive && d.IsAvailable && !d.IsOnLeave).ToListAsync(),
            Appointments = appointments,
            ActiveTickets = tickets,
            PastVisits = pastVisits,
            LabOrders = labOrders,
            Referrals = referrals,
            Notifications = notifications,
            Prescriptions = prescriptions,
            Invoices = invoices,
            SearchPhone = phone,
            BookingInput = new BookAppointmentInput
            {
                FullName = User.Identity?.Name ?? string.Empty,
                PhoneNumber = phone ?? string.Empty,
                Email = email,
                AppointmentDate = today
            }
        };

        return View(vm);
    }

    [HttpGet]
    public async Task<IActionResult> AvailableSlots(int doctorId, DateOnly date)
    {
        var slots = await _appointmentService.GetAvailableSlotsAsync(doctorId, date);
        return Json(new { slots });
    }

    [HttpGet]
    public async Task<IActionResult> DoctorsByDepartment(int departmentId)
    {
        var isAm = _loc.IsAmharic;
        var doctors = await _db.Doctors
            .Where(d => d.DepartmentId == departmentId && d.IsActive && d.IsAvailable && !d.IsOnLeave)
            .OrderBy(d => d.FullNameEn)
            .Select(d => new
            {
                id = d.Id,
                name = isAm ? d.FullNameAm : d.FullNameEn,
                specialty = isAm ? d.SpecialtyAm : d.SpecialtyEn,
                room = d.RoomNumber
            })
            .ToListAsync();
        return Json(new { doctors });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Book([Bind(Prefix = "BookingInput")] BookAppointmentInput input)
    {
        if (!await _permissions.IsGrantedAsync(UserRole.Patient, "BookAndTrackQueue"))
            return RedirectToAction("AccessDenied", "Account");

        var (patientId, _, email, phone) = await ResolveCurrentPatientAsync();

        if (!string.IsNullOrWhiteSpace(User.Identity?.Name))
            input.FullName = User.Identity.Name;
        if (!string.IsNullOrWhiteSpace(phone))
            input.PhoneNumber = phone;
        if (!string.IsNullOrWhiteSpace(email))
            input.Email = email;

        if (!ModelState.IsValid)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        // Patient-selected FreeInsurance always requires staff verification at check-in
        var (success, messageKey, appointment) = await _appointmentService.BookAppointmentAsync(input, _loc.CurrentLang, patientId);
        if (success && appointment != null)
        {
            var note = input.CoverageType == CoverageType.FreeInsurance
                ? (_loc.IsAmharic ? " (የመድህን መታወቂያዎን በሪሴፕሽን ያረጋግጡ)" : " (Bring your insurance ID for reception verification)")
                : "";
            TempData["Success"] = $"{_loc[messageKey]} ({appointment.ReferenceCode}){note}";
            return RedirectToAction(nameof(Index));
        }

        TempData["Error"] = messageKey switch
        {
            "PastDateBookingError" => _loc.IsAmharic ? "ያለፈ ቀን ወይም ሰዓት መምረጥ አይቻልም።" : "Cannot book a past date or time slot.",
            "DoctorQueueFullError" => _loc.IsAmharic ? "የሐኪሙ የዕለቱ ወረፋ ሞልቷል።" : "This doctor's appointment limit for the selected date is full.",
            _ => _loc[messageKey]
        };
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateProfile(string? allergies, string? chronicConditions, string? insuranceProvider, string? insurancePolicyNumber)
    {
        var (patientId, _, _, _) = await ResolveCurrentPatientAsync();
        if (!patientId.HasValue) return RedirectToAction(nameof(Index));

        var patient = await _db.Patients.FindAsync(patientId.Value);
        if (patient == null) return RedirectToAction(nameof(Index));

        patient.Allergies = allergies?.Trim();
        patient.ChronicConditions = chronicConditions?.Trim();

        // Changing insurance details resets staff verification status!
        var newProvider = insuranceProvider?.Trim();
        var newPolicy = insurancePolicyNumber?.Trim();
        if (!string.Equals(patient.InsurancePolicyNumber, newPolicy, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(patient.InsuranceProvider, newProvider, StringComparison.OrdinalIgnoreCase))
        {
            patient.InsuranceProvider = newProvider;
            patient.InsurancePolicyNumber = newPolicy;
            patient.IsInsuranceVerified = false;
        }

        await _db.SaveChangesAsync();
        TempData["Success"] = _loc.IsAmharic ? "መገለጫዎ ተዘምኗል።" : "Profile updated successfully.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id)
    {
        var (patientId, _, _, _) = await ResolveCurrentPatientAsync();
        var apt = await _db.Appointments.FindAsync(id);
        if (apt == null || !patientId.HasValue || apt.PatientId != patientId.Value)
        {
            TempData["Error"] = _loc["AccessDeniedTitle"];
            return RedirectToAction(nameof(Index));
        }

        var ok = await _appointmentService.CancelAppointmentAsync(id);
        TempData[ok ? "Success" : "Error"] = ok ? _loc["CancelSuccess"] : _loc["InvalidInputError"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reschedule(int id, DateOnly newDate, string newSlot)
    {
        var (patientId, _, _, _) = await ResolveCurrentPatientAsync();
        var apt = await _db.Appointments.FindAsync(id);
        if (apt == null || !patientId.HasValue || apt.PatientId != patientId.Value)
        {
            TempData["Error"] = _loc["AccessDeniedTitle"];
            return RedirectToAction(nameof(Index));
        }

        var (ok, key) = await _appointmentService.RescheduleAppointmentAsync(id, newDate, newSlot);
        TempData[ok ? "Success" : "Error"] = _loc[key];
        return RedirectToAction(nameof(Index));
    }
}
