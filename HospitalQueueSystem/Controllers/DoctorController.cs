using System.Security.Claims;
using System.Text;
using HospitalQueueSystem.Data;
using HospitalQueueSystem.Events;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Controllers;

[Authorize(Roles = "Doctor")]
public class DoctorController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly QueueService _queueService;
    private readonly HospitalEventEmitter _emitter;
    private readonly LocalizationService _loc;
    private readonly LabService _lab;
    private readonly AppointmentService _appointments;

    public DoctorController(
        ApplicationDbContext db,
        QueueService queueService,
        HospitalEventEmitter emitter,
        LocalizationService loc,
        LabService lab,
        AppointmentService appointments)
    {
        _lab = lab;
        _appointments = appointments;
        _db = db;
        _queueService = queueService;
        _emitter = emitter;
        _loc = loc;
    }

    private int? CurrentDoctorId => int.TryParse(User.FindFirstValue("DoctorId"), out var id) && id > 0 ? id : null;
    private int CurrentUserId => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : 0;
    private string Actor => User.FindFirstValue(ClaimTypes.Email) ?? "Doctor";

    public async Task<IActionResult> Index()
    {
        var docId = CurrentDoctorId;
        var doctors = await _db.Doctors
            .Include(d => d.Department)
            .Where(d => d.IsActive)
            .OrderBy(d => d.FullNameEn)
            .ToListAsync();

        var selected = docId.HasValue
            ? doctors.FirstOrDefault(d => d.Id == docId.Value)
            : null;

        var vm = new DoctorDashboardViewModel
        {
            Doctors = doctors,
            SelectedDoctor = selected
        };

        if (selected != null)
        {
            var today = DateOnly.FromDateTime(DateTime.Today);

            vm.CurrentTicket = await _db.QueueTickets
                .Include(q => q.Patient)
                .Where(q => q.DoctorId == selected.Id &&
                            (q.Status == QueueStatus.Called || q.Status == QueueStatus.InConsultation))
                .OrderByDescending(q => q.CalledAt)
                .FirstOrDefaultAsync();

            vm.WaitingQueue = await _db.QueueTickets
                .Include(q => q.Patient)
                .Where(q => q.DoctorId == selected.Id && q.Status == QueueStatus.Waiting)
                .OrderByDescending(q => q.Priority)
                .ThenBy(q => q.JoinedAt)
                .ToListAsync();

            vm.AwaitingPaymentQueue = await _db.QueueTickets
                .Include(q => q.Patient)
                .Where(q => q.DoctorId == selected.Id && q.Status == QueueStatus.AwaitingPayment)
                .OrderBy(q => q.JoinedAt)
                .ToListAsync();

            vm.TodayAppointments = await _db.Appointments
                .Include(a => a.Patient)
                .Where(a => a.DoctorId == selected.Id && a.AppointmentDate == today && a.Status != AppointmentStatus.Cancelled)
                .OrderBy(a => a.TimeSlot)
                .ToListAsync();

            var currentId = vm.CurrentTicket?.Id;
            var currentPatientId = vm.CurrentTicket?.PatientId;
            vm.CurrentReason = currentId.HasValue
                ? await _db.QueueTickets.Where(q => q.Id == currentId.Value).Select(q => q.Appointment!.Reason).FirstOrDefaultAsync()
                : null;
            vm.LabOrders = await _db.LabOrders
                .Include(o => o.Patient)
                .Where(o => o.DoctorId == selected.Id)
                .OrderByDescending(o => o.CreatedAt)
                .Take(25)
                .ToListAsync();
            vm.CurrentPatientLabOrders = currentPatientId.HasValue
                ? await _db.LabOrders.Where(o => o.PatientId == currentPatientId.Value).OrderByDescending(o => o.CreatedAt).Take(10).ToListAsync()
                : new List<LabOrder>();

            // Patients seen or scheduled with this doctor (for creating referrals)
            var relatedPatientIds = await _db.Appointments
                .Where(a => a.DoctorId == selected.Id)
                .Select(a => a.PatientId)
                .Union(_db.QueueTickets.Where(q => q.DoctorId == selected.Id).Select(q => q.PatientId))
                .Distinct()
                .ToListAsync();

            vm.DoctorPatients = relatedPatientIds.Count > 0
                ? await _db.Patients.Where(p => relatedPatientIds.Contains(p.Id)).OrderBy(p => p.FullName).ToListAsync()
                : await _db.Patients.OrderBy(p => p.FullName).Take(20).ToListAsync();

            vm.CreatedReferrals = await _db.Referrals
                .Include(r => r.Patient)
                .Include(r => r.ToDoctor)
                .Where(r => r.FromDoctorId == selected.Id)
                .OrderByDescending(r => r.CreatedAt)
                .Take(25)
                .ToListAsync();

            vm.IncomingReferrals = await _db.Referrals
                .Include(r => r.Patient)
                .Include(r => r.FromDoctor)
                .Where(r => r.ToDoctorId == selected.Id)
                .OrderByDescending(r => r.CreatedAt)
                .Take(25)
                .ToListAsync();

            // Doctor receives ONLY their own performance reports
            vm.MyPerformanceReports = await _db.ReportDeliveries
                .Where(rd => rd.RecipientRole == UserRole.Doctor && rd.RecipientDoctorId == selected.Id)
                .OrderByDescending(rd => rd.DeliveredAt)
                .Take(20)
                .ToListAsync();

            vm.Notifications = await _db.Notifications
                .Where(n =>
                    (n.IsBroadcast && (n.TargetRole == null || n.TargetRole == UserRole.Doctor)) ||
                    (n.TargetUserId.HasValue && n.TargetUserId == CurrentUserId))
                .OrderByDescending(n => n.SentAt)
                .Take(20)
                .ToListAsync();

            vm.Medications = await _db.Medications
                .Where(m => m.IsActive && m.StockQuantity > 0)
                .OrderBy(m => m.NameEn)
                .ToListAsync();

            vm.CreatedPrescriptions = await _db.Prescriptions
                .Include(p => p.Patient)
                .Include(p => p.Medication)
                .Where(p => p.DoctorId == selected.Id)
                .OrderByDescending(p => p.CreatedAt)
                .Take(25)
                .ToListAsync();
        }

        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CallNext()
    {
        var docId = CurrentDoctorId;
        if (!docId.HasValue)
        {
            TempData["Error"] = _loc["DoctorUnavailable"];
            return RedirectToAction(nameof(Index));
        }

        var (success, key, ticket) = await _queueService.CallNextPatientAsync(docId.Value);
        TempData[success ? "Success" : "Error"] = success && ticket != null
            ? $"{ticket.TicketNumber} -> {ticket.RoomNumber}"
            : _loc[key];

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> StartConsultation(int ticketId)
    {
        var docId = CurrentDoctorId;
        var ticket = await _db.QueueTickets.FindAsync(ticketId);
        if (ticket == null || !docId.HasValue || ticket.DoctorId != docId.Value)
        {
            TempData["Error"] = _loc["AccessDeniedTitle"];
            return RedirectToAction(nameof(Index));
        }

        if (ticket.RequiresPaymentBeforeTreatment)
        {
            TempData["Error"] = _loc["PaymentRequiredBeforeTreatment"];
            return RedirectToAction(nameof(Index));
        }

        await _queueService.UpdateTicketStatusAsync(ticketId, QueueStatus.InConsultation, Actor);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Complete(int ticketId)
    {
        var docId = CurrentDoctorId;
        var ticket = await _db.QueueTickets.Include(q => q.Patient).Include(q => q.Doctor).FirstOrDefaultAsync(q => q.Id == ticketId);
        if (ticket == null || !docId.HasValue || ticket.DoctorId != docId.Value)
        {
            TempData["Error"] = _loc["AccessDeniedTitle"];
            return RedirectToAction(nameof(Index));
        }

        if (ticket.RequiresPaymentBeforeTreatment)
        {
            TempData["Error"] = _loc["PaymentRequiredBeforeTreatment"];
            return RedirectToAction(nameof(Index));
        }

        // Billing is no longer created here: Free-insurance patients are never billed, and
        // "with payment" patients were already invoiced and confirmed by Finance before treatment.
        await _queueService.UpdateTicketStatusAsync(ticketId, QueueStatus.Completed, Actor);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReferToFinance(int ticketId)
    {
        var docId = CurrentDoctorId;
        if (!docId.HasValue)
        {
            TempData["Error"] = _loc["DoctorUnavailable"];
            return RedirectToAction(nameof(Index));
        }

        var (ok, key) = await _queueService.ReferToFinanceAsync(ticketId, docId.Value, Actor);
        TempData[ok ? "Success" : "Error"] = _loc[key];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreatePrescription(CreatePrescriptionInput input)
    {
        var docId = CurrentDoctorId;
        if (!docId.HasValue || !ModelState.IsValid)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var doctor = await _db.Doctors.FindAsync(docId.Value);
        var patient = await _db.Patients.FindAsync(input.PatientId);
        var med = await _db.Medications.FindAsync(input.MedicationId);

        if (doctor == null || patient == null || med == null || !med.IsActive)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        if (med.StockQuantity < input.Quantity)
        {
            TempData["Error"] = _loc["InsufficientStockError"];
            return RedirectToAction(nameof(Index));
        }

        // Coverage comes from the patient's most recent visit ticket with this doctor.
        var latestTicket = await _db.QueueTickets
            .Where(q => q.PatientId == patient.Id && q.DoctorId == doctor.Id)
            .OrderByDescending(q => q.JoinedAt)
            .FirstOrDefaultAsync();
        var coveredFree = latestTicket?.CoverageType == CoverageType.FreeInsurance;

        var rxCount = await _db.Prescriptions.CountAsync() + 1001;
        var rx = new Prescription
        {
            PrescriptionCode = $"RX-{rxCount}-{Random.Shared.Next(10, 99)}",
            PatientId = patient.Id,
            DoctorId = doctor.Id,
            MedicationId = med.Id,
            Quantity = input.Quantity,
            Dosage = input.Dosage.Trim(),
            Instructions = input.Instructions?.Trim(),
            Status = PrescriptionStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        _db.Prescriptions.Add(rx);
        await _db.SaveChangesAsync();

        await _emitter.EmitPrescriptionCreatedAsync(new PrescriptionEventArgs
        {
            EventName = "prescriptionCreated",
            PrescriptionId = rx.Id,
            PrescriptionCode = rx.PrescriptionCode,
            PatientId = patient.Id,
            PatientName = patient.FullName,
            PatientEmail = patient.Email,
            DoctorId = doctor.Id,
            DoctorNameEn = doctor.FullNameEn,
            DoctorNameAm = doctor.FullNameAm,
            MedicationId = med.Id,
            MedicationNameEn = med.NameEn,
            MedicationNameAm = med.NameAm,
            Quantity = rx.Quantity,
            TotalPrice = med.UnitPrice * rx.Quantity,
            RemainingStock = med.StockQuantity,
            ReorderLevel = med.ReorderLevel,
            CoveredFree = coveredFree,
            TriggeredBy = Actor,
            OccurredAt = DateTime.UtcNow
        });

        if (coveredFree)
        {
            // Free insurance: no invoice, but the patient still collects the medicine at the Pharmacy.
            TempData["Success"] = $"{_loc["PrescriptionFreeSuccess"]} ({rx.PrescriptionCode})";
            return RedirectToAction(nameof(Index));
        }

        TempData["Success"] = $"{_loc["PrescriptionCreatedSuccess"]} ({rx.PrescriptionCode})";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> NoShow(int ticketId)
    {
        var docId = CurrentDoctorId;
        var ticket = await _db.QueueTickets.FindAsync(ticketId);
        if (ticket == null || !docId.HasValue || ticket.DoctorId != docId.Value)
        {
            TempData["Error"] = _loc["AccessDeniedTitle"];
            return RedirectToAction(nameof(Index));
        }

        await _queueService.UpdateTicketStatusAsync(ticketId, QueueStatus.NoShow, Actor);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TogglePause()
    {
        var docId = CurrentDoctorId;
        if (docId.HasValue)
            await _queueService.ToggleDoctorPauseAsync(docId.Value);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateReferral(CreateReferralInput input)
    {
        var docId = CurrentDoctorId;
        if (!docId.HasValue)
        {
            TempData["Error"] = _loc["DoctorUnavailable"];
            return RedirectToAction(nameof(Index));
        }

        if (!ModelState.IsValid)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var fromDoc = await _db.Doctors.FindAsync(docId.Value);
        var patient = await _db.Patients.FindAsync(input.PatientId);
        if (fromDoc == null || patient == null)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        Doctor? toDoc = null;
        if (input.ToDoctorId.HasValue && input.ToDoctorId.Value > 0 &&
            (input.ReferralType == ReferralType.InternalDoctor || input.ReferralType == ReferralType.Specialist))
        {
            toDoc = await _db.Doctors.FindAsync(input.ToDoctorId.Value);
        }

        var refCount = await _db.Referrals.CountAsync() + 1001;
        var referral = new Referral
        {
            ReferenceCode = $"REF-{refCount}-{Random.Shared.Next(10, 99)}",
            PatientId = patient.Id,
            FromDoctorId = fromDoc.Id,
            ToDoctorId = toDoc?.Id,
            ReferralType = input.ReferralType,
            TargetFacilityOrSpecialty = string.IsNullOrWhiteSpace(input.TargetFacilityOrSpecialty)
                ? (toDoc?.SpecialtyEn ?? input.ReferralType.ToString())
                : input.TargetFacilityOrSpecialty.Trim(),
            Reason = input.Reason.Trim(),
            Priority = input.Priority,
            Status = ReferralStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        _db.Referrals.Add(referral);
        await _db.SaveChangesAsync();

        await _emitter.EmitReferralCreatedAsync(new ReferralEventArgs
        {
            EventName = "referralCreated",
            ReferralId = referral.Id,
            ReferenceCode = referral.ReferenceCode,
            ReferralType = referral.ReferralType,
            PatientId = patient.Id,
            PatientName = patient.FullName,
            PatientEmail = patient.Email,
            PatientPhone = patient.PhoneNumber,
            FromDoctorId = fromDoc.Id,
            FromDoctorNameEn = fromDoc.FullNameEn,
            FromDoctorNameAm = fromDoc.FullNameAm,
            ToDoctorId = toDoc?.Id,
            ToDoctorNameEn = toDoc?.FullNameEn,
            ToDoctorNameAm = toDoc?.FullNameAm,
            TargetFacilityOrSpecialty = referral.TargetFacilityOrSpecialty,
            Reason = referral.Reason,
            TriggeredBy = Actor,
            OccurredAt = DateTime.UtcNow
        });

        TempData["Success"] = $"{_loc["ReferralCreatedSuccess"]} ({referral.ReferenceCode})";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveNotes(int ticketId, string? symptoms, string? diagnosis)
    {
        var ticket = await OwnActiveTicketAsync(ticketId);
        if (ticket == null || ticket.RequiresPaymentBeforeTreatment ||
            symptoms?.Length > 500 || diagnosis?.Length > 500)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        ticket.Symptoms = symptoms?.Trim();
        ticket.Diagnosis = diagnosis?.Trim();
        await _db.SaveChangesAsync();
        TempData["Success"] = _loc["NotesSavedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> OrderLab(int ticketId, string[] testNames, string? note)
    {
        var docId = CurrentDoctorId;
        if (!docId.HasValue || testNames.Length == 0 || note?.Length > 300)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var ok = false;
        var key = "InvalidInputError";
        foreach (var testName in testNames.Distinct())
        {
            (ok, key) = await _lab.OrderAsync(ticketId, docId.Value, testName, note, Actor);
            if (!ok) break;
        }
        TempData[ok ? "Success" : "Error"] = _loc[key];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BookFollowUp(int ticketId, DateOnly date, string timeSlot, string? reason)
    {
        var ticket = await OwnActiveTicketAsync(ticketId);
        if (ticket?.Patient == null || date <= DateOnly.FromDateTime(DateTime.Today) ||
            !AppointmentService.DefaultTimeSlots.Contains(timeSlot) || reason?.Length > 250)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var patient = ticket.Patient;
        var (ok, key, apt) = await _appointments.BookAppointmentAsync(new BookAppointmentInput
        {
            FullName = patient.FullName,
            PhoneNumber = patient.PhoneNumber,
            Email = patient.Email,
            DepartmentId = ticket.DepartmentId,
            DoctorId = ticket.DoctorId,
            AppointmentDate = date,
            TimeSlot = timeSlot,
            Reason = reason,
            CoverageType = ticket.CoverageType
        }, patient.PreferredLanguage);

        if (!ok || apt == null)
        {
            TempData["Error"] = _loc[key];
            return RedirectToAction(nameof(Index));
        }

        var user = await _db.AppUsers.FirstOrDefaultAsync(u => u.Role == UserRole.Patient && u.PatientId == patient.Id);
        _db.Notifications.Add(new NotificationRecord
        {
            TitleEn = $"Follow-up appointment: {apt.ReferenceCode}",
            TitleAm = $"ተከታይ ቀጠሮ: {apt.ReferenceCode}",
            MessageEn = $"Your doctor booked you for {date:yyyy-MM-dd} at {timeSlot}.",
            MessageAm = $"ዶክተርዎ ለ{date:yyyy-MM-dd} ሰዓት {timeSlot} ቀጠሮ ይዘውልዎታል።",
            IsBroadcast = false,
            TargetRole = UserRole.Patient,
            TargetUserId = user?.Id,
            TargetUserEmail = user?.Email ?? patient.Email,
            Channel = "Event:followUp",
            SentBy = Actor,
            SentAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();

        TempData["Success"] = $"{_loc["FollowUpBookedSuccess"]} ({apt.ReferenceCode}: {date:yyyy-MM-dd} {timeSlot})";
        return RedirectToAction(nameof(Index));
    }

    private async Task<QueueTicket?> OwnActiveTicketAsync(int ticketId)
    {
        var docId = CurrentDoctorId;
        if (!docId.HasValue) return null;
        return await _db.QueueTickets
            .Include(q => q.Patient)
            .FirstOrDefaultAsync(q => q.Id == ticketId && q.DoctorId == docId.Value &&
                (q.Status == QueueStatus.Called || q.Status == QueueStatus.InConsultation));
    }

    [HttpGet]
    public async Task<IActionResult> DownloadMyReport(int deliveryId)
    {
        var docId = CurrentDoctorId;
        var delivery = await _db.ReportDeliveries.FirstOrDefaultAsync(rd =>
            rd.Id == deliveryId &&
            rd.RecipientRole == UserRole.Doctor &&
            docId.HasValue &&
            rd.RecipientDoctorId == docId.Value);

        if (delivery == null || string.IsNullOrEmpty(delivery.ContentCsv))
        {
            TempData["Error"] = _loc["ReportNotReadyError"];
            return RedirectToAction(nameof(Index));
        }

        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(delivery.ContentCsv)).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"MyPerformance_{delivery.Id}_{DateTime.UtcNow:yyyyMMdd}.csv");
    }
}
