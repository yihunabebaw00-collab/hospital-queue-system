using System.Security.Claims;
using HospitalQueueSystem.Data;
using HospitalQueueSystem.Events;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Controllers;

[Authorize(Roles = "FinanceOfficer")]
public class FinanceController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly HospitalEventEmitter _emitter;
    private readonly LocalizationService _loc;
    private readonly QueueService _queueService;
    private readonly LabService _lab;
    private readonly CodeGenerator _codes;
    private readonly PermissionService _permissions;

    public FinanceController(
        ApplicationDbContext db,
        HospitalEventEmitter emitter,
        LocalizationService loc,
        QueueService queueService,
        LabService lab,
        CodeGenerator codes,
        PermissionService permissions)
    {
        _lab = lab;
        _db = db;
        _emitter = emitter;
        _loc = loc;
        _queueService = queueService;
        _codes = codes;
        _permissions = permissions;
    }

    private string Actor => User.FindFirstValue(ClaimTypes.Email) ?? "FinanceOfficer";

    public async Task<IActionResult> Index(string? statusFilter, string? search)
    {
        if (!await _permissions.IsGrantedAsync(UserRole.FinanceOfficer, "ManageBillingAndPayments"))
            return RedirectToAction("AccessDenied", "Account");

        var query = _db.BillingInvoices.Include(b => b.Patient).Include(b => b.Prescription).AsQueryable();

        if (!string.IsNullOrWhiteSpace(statusFilter) && Enum.TryParse<InvoiceStatus>(statusFilter, out var st))
            query = query.Where(b => b.Status == st);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLower();
            query = query.Where(b =>
                b.InvoiceNumber.ToLower().Contains(s) ||
                b.Description.ToLower().Contains(s) ||
                (b.Patient != null && (b.Patient.FullName.ToLower().Contains(s) || b.Patient.PhoneNumber.Contains(s))));
        }

        var todayLocal = HospitalClock.Today;
        var allInvoices = await _db.BillingInvoices.ToListAsync();
        var todayPaid = allInvoices
            .Where(i => i.Status == InvoiceStatus.Paid && i.PaidAt.HasValue && DateOnly.FromDateTime(HospitalClock.ToLocal(i.PaidAt.Value)) == todayLocal)
            .ToList();

        var referred = await _db.QueueTickets
            .Include(q => q.Patient).Include(q => q.Doctor)
            .Where(q => q.Status == QueueStatus.AwaitingPayment && q.VisitDate == todayLocal)
            .OrderBy(q => q.JoinedAt).ToListAsync();

        var referredNumbers = referred.Select(r => r.TicketNumber).ToList();
        var ticketInvoices = (await _db.BillingInvoices
                .Where(b => b.Category == InvoiceCategory.Consultation && b.Status == InvoiceStatus.Pending && b.RelatedReferenceCode != null && referredNumbers.Contains(b.RelatedReferenceCode))
                .ToListAsync())
            .GroupBy(b => b.RelatedReferenceCode!)
            .ToDictionary(g => g.Key, g => g.First());

        var defaultFee = await _db.SystemSettings.Select(s => s.DefaultConsultationFee).FirstOrDefaultAsync();
        if (defaultFee <= 0) defaultFee = 250m;

        var vm = new FinanceDashboardViewModel
        {
            ReferredTickets = referred,
            TicketInvoices = referred.Where(t => ticketInvoices.ContainsKey(t.TicketNumber)).ToDictionary(t => t.Id, t => ticketInvoices[t.TicketNumber]),
            DefaultConsultationFee = defaultFee,
            TotalCollected = allInvoices.Where(i => i.Status == InvoiceStatus.Paid).Sum(i => i.Amount),
            TodayCollected = todayPaid.Sum(i => i.Amount),
            TodayCashCollected = todayPaid.Where(i => i.PaymentMethod == PaymentMethod.Cash).Sum(i => i.Amount),
            TodayCardCollected = todayPaid.Where(i => i.PaymentMethod == PaymentMethod.Card).Sum(i => i.Amount),
            TodayMobileCollected = todayPaid.Where(i => i.PaymentMethod == PaymentMethod.MobileMoney).Sum(i => i.Amount),
            TodayInsuranceCollected = todayPaid.Where(i => i.PaymentMethod == PaymentMethod.Insurance).Sum(i => i.Amount),
            PendingAmount = allInvoices.Where(i => i.Status == InvoiceStatus.Pending).Sum(i => i.Amount),
            PaidCount = allInvoices.Count(i => i.Status == InvoiceStatus.Paid),
            PendingCount = allInvoices.Count(i => i.Status == InvoiceStatus.Pending),
            Invoices = await query.OrderBy(i => i.Status).ThenByDescending(i => i.CreatedAt).Take(80).ToListAsync(),
            Patients = await _db.Patients.OrderBy(p => p.FullName).ToListAsync(),
            Notifications = await _db.Notifications.Where(n => n.TargetRole == UserRole.FinanceOfficer || (n.IsBroadcast && n.TargetRole == null)).OrderByDescending(n => n.SentAt).Take(20).ToListAsync(),
            StatusFilter = statusFilter,
            Search = search
        };

        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateInvoice(int patientId, InvoiceCategory category, string description, decimal amount)
    {
        var patient = await _db.Patients.FindAsync(patientId);
        if (patient == null || string.IsNullOrWhiteSpace(description) || amount <= 0)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var invoice = new BillingInvoice
        {
            InvoiceNumber = await _codes.NextInvoiceNumberAsync(),
            PatientId = patient.Id,
            Category = category,
            Description = description.Trim(),
            Amount = amount,
            Status = InvoiceStatus.Pending,
            CreatedBy = Actor,
            CreatedAt = DateTime.UtcNow
        };

        _db.BillingInvoices.Add(invoice);
        await _db.SaveChangesAsync();

        await _emitter.EmitBillingEventAsync(new BillingEventArgs
        {
            EventName = "invoiceCreated",
            InvoiceId = invoice.Id,
            InvoiceNumber = invoice.InvoiceNumber,
            PatientId = patient.Id,
            PatientName = patient.FullName,
            PatientEmail = patient.Email,
            Category = invoice.Category,
            Description = invoice.Description,
            Amount = invoice.Amount,
            TriggeredBy = Actor,
            OccurredAt = DateTime.UtcNow
        });

        TempData["Success"] = $"{_loc["InvoiceCreatedSuccess"]} ({invoice.InvoiceNumber})";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateConsultationInvoice(int ticketId, decimal amount)
    {
        var ticket = await _db.QueueTickets.Include(q => q.Patient).Include(q => q.Doctor).FirstOrDefaultAsync(q => q.Id == ticketId);
        if (ticket == null || ticket.PaymentStatus != QueuePaymentStatus.Pending || amount <= 0)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var exists = await _db.BillingInvoices.AnyAsync(b =>
            b.RelatedReferenceCode == ticket.TicketNumber && b.Category == InvoiceCategory.Consultation && b.Status == InvoiceStatus.Pending);
        if (exists)
        {
            TempData["Error"] = _loc["InvoiceAlreadyExistsError"];
            return RedirectToAction(nameof(Index));
        }

        var invoice = new BillingInvoice
        {
            InvoiceNumber = await _codes.NextInvoiceNumberAsync(),
            PatientId = ticket.PatientId,
            Category = InvoiceCategory.Consultation,
            Description = $"Consultation with {ticket.Doctor?.FullNameEn} ({ticket.TicketNumber})",
            Amount = amount,
            Status = InvoiceStatus.Pending,
            RelatedReferenceCode = ticket.TicketNumber,
            CreatedBy = Actor,
            CreatedAt = DateTime.UtcNow
        };
        _db.BillingInvoices.Add(invoice);
        await _db.SaveChangesAsync();

        await _emitter.EmitBillingEventAsync(new BillingEventArgs
        {
            EventName = "invoiceCreated",
            InvoiceId = invoice.Id,
            InvoiceNumber = invoice.InvoiceNumber,
            PatientId = ticket.PatientId,
            PatientName = ticket.Patient?.FullName ?? "Patient",
            PatientEmail = ticket.Patient?.Email,
            Category = invoice.Category,
            Description = invoice.Description,
            Amount = invoice.Amount,
            TriggeredBy = Actor,
            OccurredAt = DateTime.UtcNow
        });

        TempData["Success"] = $"{_loc["InvoiceCreatedSuccess"]} ({invoice.InvoiceNumber})";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmPayment(int invoiceId, PaymentMethod paymentMethod, string? paymentReference = null)
    {
        var invoice = await _db.BillingInvoices.Include(b => b.Patient).FirstOrDefaultAsync(b => b.Id == invoiceId);
        if (invoice == null || invoice.Status != InvoiceStatus.Pending)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        invoice.Status = InvoiceStatus.Paid;
        invoice.PaymentMethod = paymentMethod;
        invoice.PaymentReference = paymentReference?.Trim();
        invoice.PaidAt = DateTime.UtcNow;
        invoice.ProcessedBy = Actor;
        invoice.ConcurrencyToken = Guid.NewGuid();

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            TempData["Error"] = _loc.IsAmharic ? "ይህ ደረሰኝ በሌላ ሰው ቀድሞ ተስተናግዷል።" : "This invoice was already updated by another officer.";
            return RedirectToAction(nameof(Index));
        }

        await _emitter.EmitBillingEventAsync(new BillingEventArgs
        {
            EventName = "paymentCompleted",
            InvoiceId = invoice.Id,
            InvoiceNumber = invoice.InvoiceNumber,
            PatientId = invoice.PatientId,
            PatientName = invoice.Patient?.FullName ?? "Patient",
            PatientEmail = invoice.Patient?.Email,
            Category = invoice.Category,
            Description = invoice.Description,
            Amount = invoice.Amount,
            PaymentMethod = paymentMethod,
            TriggeredBy = Actor,
            OccurredAt = DateTime.UtcNow
        });

        if (invoice.Category == InvoiceCategory.Consultation && !string.IsNullOrEmpty(invoice.RelatedReferenceCode))
            await _queueService.MarkTicketPaidAsync(invoice.RelatedReferenceCode, Actor);
        if (invoice.Category == InvoiceCategory.Laboratory && !string.IsNullOrEmpty(invoice.RelatedReferenceCode))
            await _lab.MarkPaidAsync(invoice.RelatedReferenceCode, Actor);

        TempData["Success"] = $"{_loc["PaymentConfirmedSuccess"]} ({invoice.InvoiceNumber})";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WaiveInvoice(int invoiceId, string reason)
    {
        var invoice = await _db.BillingInvoices.Include(b => b.Patient).FirstOrDefaultAsync(b => b.Id == invoiceId);
        if (invoice == null || invoice.Status != InvoiceStatus.Pending || string.IsNullOrWhiteSpace(reason))
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        invoice.Status = InvoiceStatus.Waived;
        invoice.ReasonNote = reason.Trim();
        invoice.ProcessedBy = Actor;
        invoice.PaidAt = DateTime.UtcNow;
        invoice.ConcurrencyToken = Guid.NewGuid();
        await _db.SaveChangesAsync();

        if (invoice.Category == InvoiceCategory.Consultation && !string.IsNullOrEmpty(invoice.RelatedReferenceCode))
            await _queueService.MarkTicketPaidAsync(invoice.RelatedReferenceCode, Actor);
        if (invoice.Category == InvoiceCategory.Laboratory && !string.IsNullOrEmpty(invoice.RelatedReferenceCode))
            await _lab.MarkPaidAsync(invoice.RelatedReferenceCode, Actor);

        TempData["Success"] = _loc.IsAmharic ? "ደረሰኙ በነፃ ተላልፏል (Waived)።" : $"Invoice {invoice.InvoiceNumber} waived.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RefundInvoice(int invoiceId, string reason)
    {
        var invoice = await _db.BillingInvoices.Include(b => b.Patient).FirstOrDefaultAsync(b => b.Id == invoiceId);
        if (invoice == null || invoice.Status != InvoiceStatus.Paid || string.IsNullOrWhiteSpace(reason))
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        invoice.Status = InvoiceStatus.Refunded;
        invoice.ReasonNote = reason.Trim();
        invoice.RefundedAt = DateTime.UtcNow;
        invoice.ProcessedBy = Actor;
        invoice.ConcurrencyToken = Guid.NewGuid();
        await _db.SaveChangesAsync();

        await _emitter.EmitBillingEventAsync(new BillingEventArgs
        {
            EventName = "invoiceRefunded",
            InvoiceId = invoice.Id,
            InvoiceNumber = invoice.InvoiceNumber,
            PatientId = invoice.PatientId,
            PatientName = invoice.Patient?.FullName ?? "Patient",
            PatientEmail = invoice.Patient?.Email,
            Category = invoice.Category,
            Description = $"REFUND: {invoice.Description} ({reason.Trim()})",
            Amount = invoice.Amount,
            TriggeredBy = Actor,
            OccurredAt = DateTime.UtcNow
        });

        TempData["Success"] = _loc.IsAmharic ? "ክፍያው ተመልሷል (Refunded)።" : $"Invoice {invoice.InvoiceNumber} refunded.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelInvoice(int invoiceId)
    {
        var invoice = await _db.BillingInvoices.Include(b => b.Patient).FirstOrDefaultAsync(b => b.Id == invoiceId);
        if (invoice == null || invoice.Status != InvoiceStatus.Pending)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        invoice.Status = InvoiceStatus.Cancelled;
        invoice.ProcessedBy = Actor;
        invoice.ConcurrencyToken = Guid.NewGuid();
        await _db.SaveChangesAsync();

        await _emitter.EmitBillingEventAsync(new BillingEventArgs
        {
            EventName = "invoiceCancelled",
            InvoiceId = invoice.Id,
            InvoiceNumber = invoice.InvoiceNumber,
            PatientId = invoice.PatientId,
            PatientName = invoice.Patient?.FullName ?? "Patient",
            PatientEmail = invoice.Patient?.Email,
            Category = invoice.Category,
            Description = invoice.Description,
            Amount = invoice.Amount,
            TriggeredBy = Actor,
            OccurredAt = DateTime.UtcNow
        });

        if (invoice.Category == InvoiceCategory.Laboratory && !string.IsNullOrEmpty(invoice.RelatedReferenceCode))
            await _lab.CancelAsync(invoice.RelatedReferenceCode, Actor);
        if (invoice.Category == InvoiceCategory.Consultation && !string.IsNullOrEmpty(invoice.RelatedReferenceCode))
            await _queueService.ReleaseCancelledConsultationTicketAsync(invoice.RelatedReferenceCode, Actor);

        TempData["Success"] = _loc["CancelSuccess"];
        return RedirectToAction(nameof(Index));
    }
}
