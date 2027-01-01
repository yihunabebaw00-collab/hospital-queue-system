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
    private readonly CodeGenerator _codes;
    private readonly PermissionService _permissions;

    public DoctorController(
        ApplicationDbContext db,
        QueueService queueService,
        HospitalEventEmitter emitter,
        LocalizationService loc,
        LabService lab,
        AppointmentService appointments,
        CodeGenerator codes,
        PermissionService permissions)
    {
        _lab = lab;
        _appointments = appointments;
        _codes = codes;
        _permissions = permissions;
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
        if (!await _permissions.IsGrantedAsync(UserRole.Doctor, "CallAndConsultPatients"))
            return RedirectToAction("AccessDenied", "Account");

        var docId = CurrentDoctorId;
        var doctors = await _db.Doctors.Include(d => d.Department).Where(d => d.IsActive).OrderBy(d => d.FullNameEn).ToListAsync();
        var selected = docId.HasValue ? doctors.FirstOrDefault(d => d.Id == docId.Value) : null;

        var vm = new DoctorDashboardViewModel { Doctors = doctors, SelectedDoctor = selected };

        if (selected != null)
        {
            var today = HospitalClock.Today;

            vm.CurrentTicket = await _db.QueueTickets
                .Include(q => q.Patient)
                .Where(q => q.DoctorId == selected.Id && q.VisitDate == today &&
                            (q.Status == QueueStatus.Called || q.Status == QueueStatus.InConsultation))
                .OrderByDescending(q => q.CalledAt).FirstOrDefaultAsync();

            vm.WaitingQueue = await _db.QueueTickets
                .Include(q => q.Patient)
                .Where(q => q.DoctorId == selected.Id && q.VisitDate == today && q.Status == QueueStatus.Waiting)
                .OrderByDescending(q => q.Priority).ThenBy(q => q.JoinedAt).ToListAsync();

            vm.AwaitingPaymentQueue = await _db.QueueTickets
                .Include(q => q.Patient)
                .Where(q => q.DoctorId == selected.Id && q.VisitDate == today && q.Status == QueueStatus.AwaitingPayment)
                .OrderBy(q => q.JoinedAt).ToListAsync();

            vm.TodayAppointments = await _db.Appointments
                .Include(a => a.Patient)
                .Where(a => a.DoctorId == selected.Id && a.AppointmentDate == today && a.Status != AppointmentStatus.Cancelled)
                .OrderBy(a => a.TimeSlot).ToListAsync();

            var currentId = vm.CurrentTicket?.Id;
            var currentPatientId = vm.CurrentTicket?.PatientId;
            vm.CurrentReason = currentId.HasValue
                ? await _db.QueueTickets.Where(q => q.Id == currentId.Value).Select(q => q.Appointment!.Reason).FirstOrDefaultAsync()
                : null;
            vm.LabOrders = await _db.LabOrders.Include(o => o.Patient).Where(o => o.DoctorId == selected.Id).OrderByDescending(o => o.CreatedAt).Take(25).ToListAsync();
            vm.CurrentPatientLabOrders = currentPatientId.HasValue
                ? await _db.LabOrders.Where(o => o.PatientId == currentPatientId.Value).OrderByDescending(o => o.CreatedAt).Take(10).ToListAsync()
                : new List<LabOrder>();

            // Privacy fix: NEVER fall back to showing random patients belonging to other doctors!
            var relatedPatientIds = await _db.Appointments.Where(a => a.DoctorId == selected.Id).Select(a => a.PatientId)
                .Union(_db.QueueTickets.Where(q => q.DoctorId == selected.Id).Select(q => q.PatientId))
                .Union(_db.Referrals.Where(r => r.ToDoctorId == selected.Id).Select(r => r.PatientId))
                .Distinct().ToListAsync();

            vm.DoctorPatients = relatedPatientIds.Count > 0
                ? await _db.Patients.Where(p => relatedPatientIds.Contains(p.Id)).OrderBy(p => p.FullName).ToListAsync()
                : new List<Patient>();

            vm.CreatedReferrals = await _db.Referrals.Include(r => r.Patient).Include(r => r.ToDoctor).Where(r => r.FromDoctorId == selected.Id).OrderByDescending(r => r.CreatedAt).Take(25).ToListAsync();
            vm.IncomingReferrals = await _db.Referrals.Include(r => r.Patient).Include(r => r.FromDoctor).Where(r => r.ToDoctorId == selected.Id).OrderByDescending(r => r.CreatedAt).Take(25).ToListAsync();
            vm.MyPerformanceReports = await _db.ReportDeliveries.Where(rd => rd.RecipientRole == UserRole.Doctor && rd.RecipientDoctorId == selected.Id).OrderByDescending(rd => rd.DeliveredAt).Take(20).ToListAsync();
            vm.Notifications = await _db.Notifications.Where(n => (n.IsBroadcast && (n.TargetRole == null || n.TargetRole == UserRole.Doctor)) || (n.TargetUserId.HasValue && n.TargetUserId == CurrentUserId)).OrderByDescending(n => n.SentAt).Take(20).ToListAsync();
            vm.Medications = await _db.Medications.Where(m => m.IsActive && m.StockQuantity > 0 && (!m.ExpiryDate.HasValue || m.ExpiryDate.Value >= today)).OrderBy(m => m.NameEn).ToListAsync();
            vm.CreatedPrescriptions = await _db.Prescriptions.Include(p => p.Patient).Include(p => p.Medication).Where(p => p.DoctorId == selected.Id).OrderByDescending(p => p.CreatedAt).Take(25).ToListAsync();
        }

        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CallNext(bool completeCurrent = false)
    {
        var docId = CurrentDoctorId;
        if (!docId.HasValue)
        {
            TempData["Error"] = _loc["DoctorUnavailable"];
            return RedirectToAction(nameof(Index));
        }

        var (success, key, ticket) = await _queueService.CallNextPatientAsync(docId.Value, completeCurrent);
        if (!success && key == "ActivePatientExistsError")
        {
            TempData["Error"] = _loc.IsAmharic
                ? "እባክዎ መጀመሪያ አሁን ያለውን ታካሚ 'Complete' ወይም 'No-Show' ያድርጉ።"
                : "Please complete or mark the current patient as No-Show before calling the next patient.";
            return RedirectToAction(nameof(Index));
        }

        TempData[success ? "Success" : "Error"] = success && ticket != null ? $"{ticket.TicketNumber} -> {ticket.RoomNumber}" : _loc[key];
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
        var ticket = await _db.QueueTickets.FirstOrDefaultAsync(q => q.Id == ticketId);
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
    public async Task<IActionResult> CreatePrescription(CreatePrescriptionInput input, int? ticketId = null)
    {
        var docId = CurrentDoctorId;
        if (!docId.HasValue || !ModelState.IsValid)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var today = HospitalClock.Today;
        var doctor = await _db.Doctors.FindAsync(docId.Value);
        var patient = await _db.Patients.FindAsync(input.PatientId);
        var med = await _db.Medications.FindAsync(input.MedicationId);

        if (doctor == null || patient == null || med == null || !med.IsActive)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }
        if (med.IsExpired(today))
        {
            TempData["Error"] = _loc.IsAmharic ? "ይህ መድኃኒት ጊዜው አልፎበታል።" : "This medication batch is expired.";
            return RedirectToAction(nameof(Index));
        }
        if (med.StockQuantity < input.Quantity)
        {
            TempData["Error"] = _loc["InsufficientStockError"];
            return RedirectToAction(nameof(Index));
        }

        // Bind coverage strictly to explicit ticket (or today's active ticket), never a stale old visit
        QueueTicket? visitTicket = ticketId.HasValue
            ? await _db.QueueTickets.FirstOrDefaultAsync(q => q.Id == ticketId.Value && q.DoctorId == doctor.Id && q.PatientId == patient.Id)
            : await _db.QueueTickets.Where(q => q.PatientId == patient.Id && q.DoctorId == doctor.Id && q.VisitDate == today)
                .OrderByDescending(q => q.JoinedAt).FirstOrDefaultAsync();

        var coveredFree = visitTicket?.CoverageType == CoverageType.FreeInsurance && visitTicket.IsInsuranceVerifiedByStaff;

        var rx = new Prescription
        {
            PrescriptionCode = await _codes.NextPrescriptionCodeAsync(),
            PatientId = patient.Id,
            DoctorId = doctor.Id,
            MedicationId = med.Id,
            QueueTicketId = visitTicket?.Id,
            CoveredFree = coveredFree,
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

        TempData["Success"] = $"{_loc[coveredFree ? "PrescriptionFreeSuccess" : "PrescriptionCreatedSuccess"]} ({rx.PrescriptionCode})";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelPrescription(int prescriptionId)
    {
        var docId = CurrentDoctorId;
        var rx = await _db.Prescriptions.FirstOrDefaultAsync(p => p.Id == prescriptionId && docId.HasValue && p.DoctorId == docId.Value);
        if (rx == null || rx.Status != PrescriptionStatus.Pending)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        rx.Status = PrescriptionStatus.Cancelled;
        rx.ConcurrencyToken = Guid.NewGuid();
        var invs = await _db.BillingInvoices.Where(b => b.PrescriptionId == rx.Id && b.Status == InvoiceStatus.Pending).ToListAsync();
        foreach (var inv in invs)
        {
            inv.Status = InvoiceStatus.Cancelled;
            inv.ProcessedBy = Actor;
            inv.ReasonNote = "Cancelled by prescribing doctor";
            inv.ConcurrencyToken = Guid.NewGuid();
        }
        await _db.SaveChangesAsync();
        TempData["Success"] = _loc["CancelSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelLabOrder(int orderId)
    {
        var docId = CurrentDoctorId;
        var order = await _db.LabOrders.FirstOrDefaultAsync(o => o.Id == orderId && docId.HasValue && o.DoctorId == docId.Value);
        if (order == null || order.Status is not (LabOrderStatus.AwaitingPayment or LabOrderStatus.Pending))
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        await _lab.CancelAsync(order.OrderCode, Actor);
        TempData["Success"] = _loc["CancelSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AcceptIncomingReferral(int referralId)
    {
        var docId = CurrentDoctorId;
        var referral = await _db.Referrals.Include(r => r.Patient).FirstOrDefaultAsync(r => r.Id == referralId && docId.HasValue && r.ToDoctorId == docId.Value);
        if (referral == null || referral.Status is not (ReferralStatus.Pending or ReferralStatus.Approved))
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var today = HospitalClock.Today;
        var doc = await _db.Doctors.Include(d => d.Department).FirstOrDefaultAsync(d => d.Id == docId!.Value);
        if (doc?.Department == null) return RedirectToAction(nameof(Index));

        referral.Status = ReferralStatus.Approved;
        referral.ReviewedAt = DateTime.UtcNow;
        referral.ReviewedBy = Actor;

        var ticket = new QueueTicket
        {
            TicketNumber = await _codes.NextDailyTicketNumberAsync(doc.DepartmentId, doc.Department.Code, today),
            VisitDate = today,
            PatientId = referral.PatientId,
            DoctorId = doc.Id,
            DepartmentId = doc.DepartmentId,
            Priority = referral.Priority,
            Status = QueueStatus.Waiting,
            IsWalkIn = true,
            CoverageType = CoverageType.WithPayment,
            PaymentStatus = QueuePaymentStatus.NotRequested,
            RoomNumber = doc.RoomNumber,
            Symptoms = $"Referral {referral.ReferenceCode}: {referral.Reason}"[..Math.Min(500, ($"Referral {referral.ReferenceCode}: {referral.Reason}").Length)]
        };
        _db.QueueTickets.Add(ticket);
        await _db.SaveChangesAsync();

        TempData["Success"] = _loc.IsAmharic
            ? $"ሪፈራሉ ተቀባይነት አግኝቶ ታካሚው ወደ ወረፋዎ ገብቷል ({ticket.TicketNumber})።"
            : $"Referral accepted and patient queued ({ticket.TicketNumber}).";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RejectIncomingReferral(int referralId, string? notes)
    {
        var docId = CurrentDoctorId;
        var referral = await _db.Referrals.FirstOrDefaultAsync(r => r.Id == referralId && docId.HasValue && r.ToDoctorId == docId.Value);
        if (referral == null)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        referral.Status = ReferralStatus.Rejected;
        referral.ReviewedAt = DateTime.UtcNow;
        referral.ReviewedBy = Actor;
        referral.ReviewNotes = notes?.Trim();
        await _db.SaveChangesAsync();
        TempData["Success"] = _loc["CancelSuccess"];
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
        if (!docId.HasValue || !ModelState.IsValid)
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

        var referral = new Referral
        {
            ReferenceCode = await _codes.NextReferralCodeAsync(),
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
    public async Task<IActionResult> SaveNotes(int ticketId, string? symptoms, string? diagnosis, string? icd10Code = null, string? addendumNotes = null)
    {
        var docId = CurrentDoctorId;
        var ticket = await _db.QueueTickets.FirstOrDefaultAsync(q => q.Id == ticketId && docId.HasValue && q.DoctorId == docId.Value);
        if (ticket == null || ticket.RequiresPaymentBeforeTreatment ||
            symptoms?.Length > 500 || diagnosis?.Length > 500 || addendumNotes?.Length > 1000)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        if (ticket.Status == QueueStatus.Completed)
        {
            // Allow clinical addendum even after completion (audit-safe!)
            if (!string.IsNullOrWhiteSpace(addendumNotes))
                ticket.AddendumNotes = $"{ticket.AddendumNotes}\n[{HospitalClock.FormatDateTime(DateTime.UtcNow, false)} {Actor}]: {addendumNotes.Trim()}".Trim();
        }
        else
        {
            ticket.Symptoms = symptoms?.Trim();
            ticket.Diagnosis = diagnosis?.Trim();
            ticket.Icd10Code = icd10Code?.Trim();
        }

        ticket.ConcurrencyToken = Guid.NewGuid();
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
        if (ticket?.Patient == null || date <= HospitalClock.Today || reason?.Length > 250)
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
        }, patient.PreferredLanguage, patient.Id);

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
            rd.Id == deliveryId && rd.RecipientRole == UserRole.Doctor && docId.HasValue && rd.RecipientDoctorId == docId.Value);

        if (delivery == null || string.IsNullOrEmpty(delivery.ContentCsv))
        {
            TempData["Error"] = _loc["ReportNotReadyError"];
            return RedirectToAction(nameof(Index));
        }

        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(delivery.ContentCsv)).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"MyPerformance_{delivery.Id}_{HospitalClock.Today:yyyyMMdd}.csv");
    }
}
