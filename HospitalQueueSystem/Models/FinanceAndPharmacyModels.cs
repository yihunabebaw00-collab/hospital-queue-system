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

    public bool IsActive { get; set; } = true;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public string GetName(bool isAm) => isAm ? NameAm : NameEn;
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

    public int Quantity { get; set; } = 1;

    [Required, MaxLength(120)]
    public string Dosage { get; set; } = string.Empty;

    [MaxLength(300)]
    public string? Instructions { get; set; }

    public PrescriptionStatus Status { get; set; } = PrescriptionStatus.Pending;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DispensedAt { get; set; }

    [MaxLength(120)]
    public string? DispensedBy { get; set; }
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

    [MaxLength(60)]
    public string? RelatedReferenceCode { get; set; }

    public int? PrescriptionId { get; set; }
    public Prescription? Prescription { get; set; }

    [MaxLength(120)]
    public string CreatedBy { get; set; } = "System";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? PaidAt { get; set; }

    [MaxLength(120)]
    public string? ProcessedBy { get; set; }
}
