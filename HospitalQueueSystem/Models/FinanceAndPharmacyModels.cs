using System.ComponentModel.DataAnnotations;

namespace HospitalQueueSystem.Models;

public class Medication
{
    public int Id { get; set; }

    [Required, MaxLength(20)]
    public string Code { get; set; } = string.Empty;

    [Required, MaxLength(120)]
    public string NameEn { get; set; } = string.Empty;

    [Required, MaxLength(120)]
    public string NameAm { get; set; } = string.Empty;

    [MaxLength(40)]
    public string Unit { get; set; } = "Pack";

    public decimal UnitPrice { get; set; } = 50m;

    public int StockQuantity { get; set; } = 100;

    public int ReorderLevel { get; set; } = 15;

    // Batch / expiry safety tracking
    [MaxLength(60)]
    public string? BatchNumber { get; set; }

    public DateOnly? ExpiryDate { get; set; }

    public bool IsControlledSubstance { get; set; } = false;

    public bool IsActive { get; set; } = true;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    [ConcurrencyCheck]
    public Guid ConcurrencyToken { get; set; } = Guid.NewGuid();

    public bool IsExpired(DateOnly today) => ExpiryDate.HasValue && ExpiryDate.Value < today;

    public string GetName(bool isAm) => isAm ? NameAm : NameEn;
}

public class StockMovement
{
    public int Id { get; set; }

    public int MedicationId { get; set; }
    public Medication? Medication { get; set; }

    /// <summary>Positive for restock, negative for dispense/write-off.</summary>
    public int QuantityDelta { get; set; }

    public int StockAfter { get; set; }

    [Required, MaxLength(40)]
    public string Reason { get; set; } = "Adjustment"; // Restock, Dispense, ExpiredWriteOff, DamageWriteOff, Correction

    [MaxLength(60)]
    public string? BatchNumber { get; set; }

    public DateOnly? ExpiryDate { get; set; }

    [MaxLength(250)]
    public string? Notes { get; set; }

    [MaxLength(120)]
    public string PerformedBy { get; set; } = "System";

    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
}

public class Prescription
{
    public int Id { get; set; }

    [Required, MaxLength(30)]
    public string PrescriptionCode { get; set; } = string.Empty;

    public int PatientId { get; set; }
    public Patient? Patient { get; set; }

    public int DoctorId { get; set; }
    public Doctor? Doctor { get; set; }

    public int MedicationId { get; set; }
    public Medication? Medication { get; set; }

    public int? QueueTicketId { get; set; }
    public QueueTicket? QueueTicket { get; set; }

    public bool CoveredFree { get; set; } = false;

    public int Quantity { get; set; } = 1;
    public int DispensedQuantity { get; set; } = 0;

    [Required, MaxLength(120)]
    public string Dosage { get; set; } = string.Empty;

    [MaxLength(300)]
    public string? Instructions { get; set; }

    public PrescriptionStatus Status { get; set; } = PrescriptionStatus.Pending;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DispensedAt { get; set; }

    [MaxLength(120)]
    public string? DispensedBy { get; set; }

    [ConcurrencyCheck]
    public Guid ConcurrencyToken { get; set; } = Guid.NewGuid();
}

public class BillingInvoice
{
    public int Id { get; set; }

    [Required, MaxLength(30)]
    public string InvoiceNumber { get; set; } = string.Empty;

    public int PatientId { get; set; }
    public Patient? Patient { get; set; }

    public InvoiceCategory Category { get; set; } = InvoiceCategory.Consultation;

    [Required, MaxLength(250)]
    public string Description { get; set; } = string.Empty;

    public decimal Amount { get; set; }

    public InvoiceStatus Status { get; set; } = InvoiceStatus.Pending;

    public PaymentMethod? PaymentMethod { get; set; }

    [MaxLength(80)]
    public string? PaymentReference { get; set; }

    [MaxLength(60)]
    public string? RelatedReferenceCode { get; set; }

    public int? PrescriptionId { get; set; }
    public Prescription? Prescription { get; set; }

    [MaxLength(250)]
    public string? ReasonNote { get; set; }

    [MaxLength(120)]
    public string CreatedBy { get; set; } = "System";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? PaidAt { get; set; }
    public DateTime? RefundedAt { get; set; }

    [MaxLength(120)]
    public string? ProcessedBy { get; set; }

    [ConcurrencyCheck]
    public Guid ConcurrencyToken { get; set; } = Guid.NewGuid();
}
