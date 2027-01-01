using System.Security.Claims;
using HospitalQueueSystem.Data;
using HospitalQueueSystem.Events;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Controllers;

[Authorize(Roles = "Pharmacist")]
public class PharmacyController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly HospitalEventEmitter _emitter;
    private readonly LocalizationService _loc;

    public PharmacyController(ApplicationDbContext db, HospitalEventEmitter emitter, LocalizationService loc)
    {
        _db = db;
        _emitter = emitter;
        _loc = loc;
    }

    private string Actor => User.FindFirstValue(ClaimTypes.Email) ?? "Pharmacist";

    public async Task<IActionResult> Index(string? statusFilter)
    {
        var query = _db.Prescriptions
            .Include(p => p.Patient)
            .Include(p => p.Doctor)
            .Include(p => p.Medication)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(statusFilter) && Enum.TryParse<PrescriptionStatus>(statusFilter, out var st))
            query = query.Where(p => p.Status == st);

        var todayUtc = DateTime.UtcNow.Date;
        var allRx = await _db.Prescriptions.ToListAsync();
        var meds = await _db.Medications.OrderBy(m => m.NameEn).ToListAsync();

        var vm = new PharmacyDashboardViewModel
        {
            PendingCount = allRx.Count(p => p.Status == PrescriptionStatus.Pending),
            DispensedTodayCount = allRx.Count(p => p.Status == PrescriptionStatus.Dispensed && p.DispensedAt?.Date == todayUtc),
            LowStockCount = meds.Count(m => m.IsActive && m.StockQuantity <= m.ReorderLevel),
            Prescriptions = await query.OrderBy(p => p.Status).ThenByDescending(p => p.CreatedAt).Take(60).ToListAsync(),
            Medications = meds,
            PharmacyInvoices = await _db.BillingInvoices
                .Where(b => b.Category == InvoiceCategory.Pharmacy && b.PrescriptionId != null)
                .ToListAsync(),
            Notifications = await _db.Notifications
                .Where(n => n.TargetRole == UserRole.Pharmacist || (n.IsBroadcast && n.TargetRole == null))
                .OrderByDescending(n => n.SentAt)
                .Take(20)
                .ToListAsync(),
            StatusFilter = statusFilter
        };

        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DispensePrescription(int prescriptionId)
    {
        var rx = await _db.Prescriptions
            .Include(p => p.Patient)
            .Include(p => p.Doctor)
            .Include(p => p.Medication)
            .FirstOrDefaultAsync(p => p.Id == prescriptionId);

        if (rx == null || rx.Medication == null || rx.Status != PrescriptionStatus.Pending)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        // A paying patient's prescription has an invoice; no medicine until it is paid.
        var invoices = await _db.BillingInvoices.Where(b => b.PrescriptionId == rx.Id).ToListAsync();
        if (invoices.Count > 0 && !invoices.Any(i => i.Status is InvoiceStatus.Paid or InvoiceStatus.Waived))
        {
            TempData["Error"] = _loc["PharmacyPaymentRequired"];
            return RedirectToAction(nameof(Index));
        }

        if (rx.Medication.StockQuantity < rx.Quantity)
        {
            TempData["Error"] = _loc["InsufficientStockError"];
            return RedirectToAction(nameof(Index));
        }

        rx.Medication.StockQuantity -= rx.Quantity;
        rx.Medication.UpdatedAt = DateTime.UtcNow;
        rx.Status = PrescriptionStatus.Dispensed;
        rx.DispensedAt = DateTime.UtcNow;
        rx.DispensedBy = Actor;
        await _db.SaveChangesAsync();

        await _emitter.EmitMedicationDispensedAsync(new PrescriptionEventArgs
        {
            EventName = "medicationDispensed",
            PrescriptionId = rx.Id,
            PrescriptionCode = rx.PrescriptionCode,
            PatientId = rx.PatientId,
            PatientName = rx.Patient?.FullName ?? "Patient",
            PatientEmail = rx.Patient?.Email,
            DoctorId = rx.DoctorId,
            DoctorNameEn = rx.Doctor?.FullNameEn ?? string.Empty,
            DoctorNameAm = rx.Doctor?.FullNameAm ?? string.Empty,
            MedicationId = rx.MedicationId,
            MedicationNameEn = rx.Medication.NameEn,
            MedicationNameAm = rx.Medication.NameAm,
            Quantity = rx.Quantity,
            TotalPrice = rx.Medication.UnitPrice * rx.Quantity,
            RemainingStock = rx.Medication.StockQuantity,
            ReorderLevel = rx.Medication.ReorderLevel,
            TriggeredBy = Actor,
            OccurredAt = DateTime.UtcNow
        });

        TempData["Success"] = $"{_loc["MedicationDispensedSuccess"]} ({rx.PrescriptionCode})";
        return RedirectToAction(nameof(Index));
    }
}
