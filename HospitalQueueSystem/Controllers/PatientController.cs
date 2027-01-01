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
    private readonly LocalizationService _loc;

    public PatientController(
        ApplicationDbContext db,
        AppointmentService appointmentService,
        QueueService queueService,
        LocalizationService loc)
    {
        _db = db;
        _appointmentService = appointmentService;
        _queueService = queueService;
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
            (!string.IsNullOrEmpty(phone) && p.PhoneNumber == phone) ||
            (!string.IsNullOrEmpty(email) && p.Email == email));

        return (patient?.Id, userId, email, phone);
    }

    public async Task<IActionResult> Index()
    {
        var (patientId, userId, email, phone) = await ResolveCurrentPatientAsync();

        var appointments = patientId.HasValue
            ? await _db.Appointments
                .Include(a => a.Patient)
                .Include(a => a.Doctor)
                .Include(a => a.Department)
                .Where(a => a.PatientId == patientId.Value)
                .OrderByDescending(a => a.AppointmentDate)
                .ThenBy(a => a.TimeSlot)
                .Take(30)
                .ToListAsync()
            : new List<Appointment>();

        var tickets = patientId.HasValue
            ? await _db.QueueTickets
                .Include(q => q.Patient)
                .Include(q => q.Doctor)
                .Include(q => q.Department)
                .Where(q => q.PatientId == patientId.Value &&
                            (q.Status == QueueStatus.Waiting || q.Status == QueueStatus.Called || q.Status == QueueStatus.InConsultation || q.Status == QueueStatus.AwaitingPayment || q.Status == QueueStatus.AtLaboratory))
                .OrderByDescending(q => q.Priority)
                .ThenBy(q => q.JoinedAt)
                .ToListAsync()
            : new List<QueueTicket>();

        var aheadMap = new Dictionary<int, int>();
        foreach (var t in tickets)
        {
            aheadMap[t.Id] = await _queueService.GetPatientsAheadCountAsync(t);
        }
        ViewBag.AheadMap = aheadMap;

        var referrals = patientId.HasValue
            ? await _db.Referrals
                .Include(r => r.FromDoctor)
                .Include(r => r.ToDoctor)
                .Where(r => r.PatientId == patientId.Value)
                .OrderByDescending(r => r.CreatedAt)
                .Take(20)
                .ToListAsync()
            : new List<Referral>();

        var notifications = await _db.Notifications
            .Where(n =>
                (n.IsBroadcast && (n.TargetRole == null || n.TargetRole == UserRole.Patient)) ||
                (n.TargetUserId.HasValue && n.TargetUserId == userId) ||
                (!n.IsBroadcast && n.TargetUserId == null && !string.IsNullOrEmpty(email) && n.TargetUserEmail == email))
            .OrderByDescending(n => n.SentAt)
            .Take(20)
            .ToListAsync();

        var prescriptions = patientId.HasValue
            ? await _db.Prescriptions
                .Include(p => p.Doctor)
                .Include(p => p.Medication)
                .Where(p => p.PatientId == patientId.Value)
                .OrderByDescending(p => p.CreatedAt)
                .Take(20)
                .ToListAsync()
            : new List<Prescription>();

        var invoices = patientId.HasValue
            ? await _db.BillingInvoices
                .Where(b => b.PatientId == patientId.Value)
                .OrderByDescending(b => b.CreatedAt)
                .Take(20)
                .ToListAsync()
            : new List<BillingInvoice>();

        var vm = new PatientPortalViewModel
        {
            Departments = await _db.Departments.OrderBy(d => d.NameEn).ToListAsync(),
            Doctors = await _db.Doctors.Include(d => d.Department).Where(d => d.IsActive && d.IsAvailable && !d.IsOnLeave).ToListAsync(),
            Appointments = appointments,
            ActiveTickets = tickets,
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
                AppointmentDate = DateOnly.FromDateTime(DateTime.Today)
            }
        };

        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Book([Bind(Prefix = "BookingInput")] BookAppointmentInput input)
    {
        var (_, _, email, phone) = await ResolveCurrentPatientAsync();

        // Bind strictly to authenticated patient identity so a patient cannot book under someone else's phone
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

        var (success, messageKey, appointment) = await _appointmentService.BookAppointmentAsync(input, _loc.CurrentLang);
        if (success && appointment != null)
        {
            TempData["Success"] = $"{_loc[messageKey]} ({appointment.ReferenceCode})";
            return RedirectToAction(nameof(Index));
        }

        TempData["Error"] = _loc[messageKey];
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
