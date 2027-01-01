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
    private readonly PermissionService _permissions;
    private readonly LocalizationService _loc;

    public PharmacyController(ApplicationDbContext db, HospitalEventEmitter emitter, PermissionService permissions, LocalizationService loc)
    {
        _db = db;
        _emitter = emitter;
        _permissions = permissions;
        _loc = loc;
    }

    private string Actor => User.FindFirstValue(ClaimTypes.Email) ?? "Pharmacist";

    public async Task<IActionResult> Index(string? statusFilter)
    {
        if (!await _permissions.IsGrantedAsync(UserRole.Pharmacist, "DispensePrescriptions"))
            return RedirectToAction("AccessDenied", "Account");

        var query = _db.Prescriptions.Include(p => p.Patient).Include(p => p.Doctor).Include(p => p.Medication).AsQueryable();

        if (!string.IsNullOrWhiteSpace(statusFilter) && Enum.TryParse<PrescriptionStatus>(statusFilter, out var st))
            query = query.Where(p => p.Status == st);

        var todayLocal = HospitalClock.Today;
        var allRx = await _db.Prescriptions.ToListAsync();
        var meds = await _db.Medications.OrderBy(m => m.NameEn).ToListAsync();

        var vm = new PharmacyDashboardViewModel
        {
            PendingCount = allRx.Count(p => p.Status == PrescriptionStatus.Pending),
            DispensedTodayCount = allRx.Count(p => p.Status == PrescriptionStatus.Dispensed && p.DispensedAt.HasValue && DateOnly.FromDateTime(HospitalClock.ToLocal(p.DispensedAt.Value)) == todayLocal),
            LowStockCount = meds.Count(m => m.IsActive && m.StockQuantity <= m.ReorderLevel),
            Prescriptions = await query.OrderBy(p => p.Status).ThenByDescending(p => p.CreatedAt).Take(80).ToListAsync(),
            Medications = meds,
            PharmacyInvoices = await _db.BillingInvoices.Where(b => b.Category == InvoiceCategory.Pharmacy && b.PrescriptionId != null).ToListAsync(),
            RecentStockMovements = await _db.StockMovements.Include(s => s.Medication).OrderByDescending(s => s.OccurredAt).Take(30).ToListAsync(),
            Notifications = await _db.Notifications.Where(n => n.TargetRole == UserRole.Pharmacist || (n.IsBroadcast && n.TargetRole == null)).OrderByDescending(n => n.SentAt).Take(20).ToListAsync(),
            StatusFilter = statusFilter
        };

        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DispensePrescription(int prescriptionId, int? dispenseQuantity = null)
    {
        if (!await _permissions.IsGrantedAsync(UserRole.Pharmacist, "DispensePrescriptions"))
            return RedirectToAction("AccessDenied", "Account");

        var today = HospitalClock.Today;
        var rx = await _db.Prescriptions
            .Include(p => p.Patient).Include(p => p.Doctor).Include(p => p.Medication)
            .FirstOrDefaultAsync(p => p.Id == prescriptionId);

        if (rx == null || rx.Medication == null || rx.Status != PrescriptionStatus.Pending)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        // Safety check: refuse to dispense expired medication
        if (rx.Medication.IsExpired(today))
        {
            TempData["Error"] = _loc.IsAmharic ? "ማስጠንቀቂያ: ይህ መድኃኒት የማብቂያ ቀኑ አልፏል፤ መስጠት አይቻልም!" : "Cannot dispense expired medication batch!";
            return RedirectToAction(nameof(Index));
        }

        // Critical billing fix: Paying-patient prescription MUST have a Paid/Waived invoice (never dispense free if invoice is missing!)
        if (!rx.CoveredFree)
        {
            var invoices = await _db.BillingInvoices.Where(b => b.PrescriptionId == rx.Id).ToListAsync();
            if (!invoices.Any(i => i.Status is InvoiceStatus.Paid or InvoiceStatus.Waived))
            {
                TempData["Error"] = _loc["PharmacyPaymentRequired"];
                return RedirectToAction(nameof(Index));
            }
        }

        var remainingQty = rx.Quantity - rx.DispensedQuantity;
        var qtyToDispense = dispenseQuantity.HasValue ? Math.Clamp(dispenseQuantity.Value, 1, remainingQty) : remainingQty;

        if (rx.Medication.StockQuantity < qtyToDispense)
        {
            TempData["Error"] = _loc["InsufficientStockError"];
            return RedirectToAction(nameof(Index));
        }

        rx.Medication.StockQuantity -= qtyToDispense;
        rx.Medication.UpdatedAt = DateTime.UtcNow;
        rx.Medication.ConcurrencyToken = Guid.NewGuid();

        rx.DispensedQuantity += qtyToDispense;
        if (rx.DispensedQuantity >= rx.Quantity)
            rx.Status = PrescriptionStatus.Dispensed;
        rx.DispensedAt = DateTime.UtcNow;
        rx.DispensedBy = Actor;
        rx.ConcurrencyToken = Guid.NewGuid();

        _db.StockMovements.Add(new StockMovement
        {
            MedicationId = rx.MedicationId,
            QuantityDelta = -qtyToDispense,
            StockAfter = rx.Medication.StockQuantity,
            Reason = "Dispense",
            BatchNumber = rx.Medication.BatchNumber,
            ExpiryDate = rx.Medication.ExpiryDate,
            Notes = $"Prescription {rx.PrescriptionCode}",
            PerformedBy = Actor
        });

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            TempData["Error"] = _loc.IsAmharic ? "ክምችቱ በሌላ ተጠቃሚ ተቀይሯል፤ እባክዎ እንደገና ይሞክሩ።" : "Stock was updated concurrently. Please retry.";
            return RedirectToAction(nameof(Index));
        }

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
            Quantity = qtyToDispense,
            TotalPrice = rx.Medication.UnitPrice * qtyToDispense,
            RemainingStock = rx.Medication.StockQuantity,
            ReorderLevel = rx.Medication.ReorderLevel,
            TriggeredBy = Actor,
            OccurredAt = DateTime.UtcNow
        });

        TempData["Success"] = $"{_loc["MedicationDispensedSuccess"]} ({rx.PrescriptionCode} x{qtyToDispense})";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RestockMedication(int medicationId, int quantityAdded, string? batchNumber, DateOnly? expiryDate, string? notes)
    {
        var med = await _db.Medications.FindAsync(medicationId);
        if (med == null || quantityAdded <= 0)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        med.StockQuantity += quantityAdded;
        if (!string.IsNullOrWhiteSpace(batchNumber)) med.BatchNumber = batchNumber.Trim();
        if (expiryDate.HasValue) med.ExpiryDate = expiryDate.Value;
        med.UpdatedAt = DateTime.UtcNow;
        med.ConcurrencyToken = Guid.NewGuid();

        _db.StockMovements.Add(new StockMovement
        {
            MedicationId = med.Id,
            QuantityDelta = quantityAdded,
            StockAfter = med.StockQuantity,
            Reason = "Restock",
            BatchNumber = med.BatchNumber,
            ExpiryDate = med.ExpiryDate,
            Notes = notes?.Trim(),
            PerformedBy = Actor
        });

        await _db.SaveChangesAsync();
        TempData["Success"] = _loc.IsAmharic ? "የመድኃኒት ክምችት ተጨምሯል።" : $"{med.NameEn} restocked (+{quantityAdded}).";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WriteOffStock(int medicationId, int quantityRemoved, string reason, string? notes)
    {
        var med = await _db.Medications.FindAsync(medicationId);
        if (med == null || quantityRemoved <= 0 || quantityRemoved > med.StockQuantity)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        med.StockQuantity -= quantityRemoved;
        med.UpdatedAt = DateTime.UtcNow;
        med.ConcurrencyToken = Guid.NewGuid();

        _db.StockMovements.Add(new StockMovement
        {
            MedicationId = med.Id,
            QuantityDelta = -quantityRemoved,
            StockAfter = med.StockQuantity,
            Reason = string.IsNullOrWhiteSpace(reason) ? "ExpiredWriteOff" : reason.Trim(),
            BatchNumber = med.BatchNumber,
            ExpiryDate = med.ExpiryDate,
            Notes = notes?.Trim(),
            PerformedBy = Actor
        });

        await _db.SaveChangesAsync();
        TempData["Success"] = _loc.IsAmharic ? "የክምችት ቅነሳ ተመዝግቧል።" : $"Stock write-off recorded (-{quantityRemoved}).";
        return RedirectToAction(nameof(Index));
    }
}
