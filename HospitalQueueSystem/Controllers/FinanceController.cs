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

    public FinanceController(ApplicationDbContext db, HospitalEventEmitter emitter, LocalizationService loc, QueueService queueService, LabService lab)
    {
        _lab = lab;
        _db = db;
        _emitter = emitter;
        _loc = loc;
        _queueService = queueService;
    }

    private string Actor => User.FindFirstValue(ClaimTypes.Email) ?? "FinanceOfficer";

    public async Task<IActionResult> Index(string? statusFilter, string? search)
    {
        var query = _db.BillingInvoices
            .Include(b => b.Patient)
            .Include(b => b.Prescription)
            .AsQueryable();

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

        var todayUtc = DateTime.UtcNow.Date;
        var allInvoices = await _db.BillingInvoices.ToListAsync();

        var referred = await _db.QueueTickets
            .Include(q => q.Patient)
            .Include(q => q.Doctor)
            .Where(q => q.Status == QueueStatus.AwaitingPayment && q.CoverageType == CoverageType.WithPayment)
            .OrderBy(q => q.JoinedAt)
            .ToListAsync();

        var referredNumbers = referred.Select(r => r.TicketNumber).ToList();
        var ticketInvoices = (await _db.BillingInvoices
                .Where(b => b.Category == InvoiceCategory.Consultation &&
                            b.Status == InvoiceStatus.Pending &&
                            b.RelatedReferenceCode != null &&
                            referredNumbers.Contains(b.RelatedReferenceCode))
                .ToListAsync())
            .GroupBy(b => b.RelatedReferenceCode!)
            .ToDictionary(g => g.Key, g => g.First());

        var defaultFee = await _db.SystemSettings.Select(s => s.DefaultConsultationFee).FirstOrDefaultAsync();
        if (defaultFee <= 0) defaultFee = 250m;

        var vm = new FinanceDashboardViewModel
        {
            ReferredTickets = referred,
            TicketInvoices = referred
                .Where(t => ticketInvoices.ContainsKey(t.TicketNumber))
                .ToDictionary(t => t.Id, t => ticketInvoices[t.TicketNumber]),
            DefaultConsultationFee = defaultFee,
            TotalCollected = allInvoices.Where(i => i.Status == InvoiceStatus.Paid).Sum(i => i.Amount),
            TodayCollected = allInvoices.Where(i => i.Status == InvoiceStatus.Paid && i.PaidAt?.Date == todayUtc).Sum(i => i.Amount),
            PendingAmount = allInvoices.Where(i => i.Status == InvoiceStatus.Pending).Sum(i => i.Amount),
            PaidCount = allInvoices.Count(i => i.Status == InvoiceStatus.Paid),
            PendingCount = allInvoices.Count(i => i.Status == InvoiceStatus.Pending),
            Invoices = await query.OrderBy(i => i.Status).ThenByDescending(i => i.CreatedAt).Take(60).ToListAsync(),
            Patients = await _db.Patients.OrderBy(p => p.FullName).ToListAsync(),
            Notifications = await _db.Notifications
                .Where(n => n.TargetRole == UserRole.FinanceOfficer || (n.IsBroadcast && n.TargetRole == null))
                .OrderByDescending(n => n.SentAt)
                .Take(20)
                .ToListAsync(),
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

        var count = await _db.BillingInvoices.CountAsync() + 1001;
        var invoice = new BillingInvoice
        {
            InvoiceNumber = $"INV-{count}-{Random.Shared.Next(10, 99)}",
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

    /// <summary>Finance creates the consultation invoice for a patient the doctor referred for payment.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateConsultationInvoice(int ticketId, decimal amount)
    {
        var ticket = await _db.QueueTickets
            .Include(q => q.Patient)
            .Include(q => q.Doctor)
            .FirstOrDefaultAsync(q => q.Id == ticketId);

        if (ticket == null || ticket.CoverageType != CoverageType.WithPayment ||
            ticket.PaymentStatus != QueuePaymentStatus.Pending || amount <= 0)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var exists = await _db.BillingInvoices.AnyAsync(b =>
            b.RelatedReferenceCode == ticket.TicketNumber &&
            b.Category == InvoiceCategory.Consultation &&
            b.Status == InvoiceStatus.Pending);
        if (exists)
        {
            TempData["Error"] = _loc["InvoiceAlreadyExistsError"];
            return RedirectToAction(nameof(Index));
        }

        var count = await _db.BillingInvoices.CountAsync() + 1001;
        var invoice = new BillingInvoice
        {
            InvoiceNumber = $"INV-{count}-{Random.Shared.Next(10, 99)}",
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
    public async Task<IActionResult> ConfirmPayment(int invoiceId, PaymentMethod paymentMethod)
    {
        var invoice = await _db.BillingInvoices
            .Include(b => b.Patient)
            .FirstOrDefaultAsync(b => b.Id == invoiceId);

        if (invoice == null || invoice.Status != InvoiceStatus.Pending)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        invoice.Status = InvoiceStatus.Paid;
        invoice.PaymentMethod = paymentMethod;
        invoice.PaidAt = DateTime.UtcNow;
        invoice.ProcessedBy = Actor;
        await _db.SaveChangesAsync();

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

        // Consultation payment for a queued patient: release them back to the doctor.
        if (invoice.Category == InvoiceCategory.Consultation && !string.IsNullOrEmpty(invoice.RelatedReferenceCode))
            await _queueService.MarkTicketPaidAsync(invoice.RelatedReferenceCode, Actor);

        // Lab payment: release the order to the laboratory.
        if (invoice.Category == InvoiceCategory.Laboratory && !string.IsNullOrEmpty(invoice.RelatedReferenceCode))
            await _lab.MarkPaidAsync(invoice.RelatedReferenceCode, Actor);

        TempData["Success"] = $"{_loc["PaymentConfirmedSuccess"]} ({invoice.InvoiceNumber})";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelInvoice(int invoiceId)
    {
        var invoice = await _db.BillingInvoices
            .Include(b => b.Patient)
            .FirstOrDefaultAsync(b => b.Id == invoiceId);

        if (invoice == null || invoice.Status != InvoiceStatus.Pending)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        invoice.Status = InvoiceStatus.Cancelled;
        invoice.ProcessedBy = Actor;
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

        TempData["Success"] = _loc["CancelSuccess"];
        return RedirectToAction(nameof(Index));
    }
}
