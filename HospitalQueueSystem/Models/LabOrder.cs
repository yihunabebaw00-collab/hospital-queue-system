using System.ComponentModel.DataAnnotations;

namespace HospitalQueueSystem.Models;

public class LabOrder
{
    public int Id { get; set; }

    [Required, MaxLength(30)]
    public string OrderCode { get; set; } = string.Empty;

    public int QueueTicketId { get; set; }
    public QueueTicket? QueueTicket { get; set; }

    public int PatientId { get; set; }
    public Patient? Patient { get; set; }

    public int DoctorId { get; set; }
    public Doctor? Doctor { get; set; }

    [Required, MaxLength(100)]
    public string TestName { get; set; } = string.Empty;

    [MaxLength(300)]
    public string? ClinicalNote { get; set; }

    public LabOrderStatus Status { get; set; } = LabOrderStatus.Pending;

    [MaxLength(1000)]
    public string? Result { get; set; }

    [MaxLength(120)]
    public string? ReferenceRange { get; set; }

    public bool IsAbnormal { get; set; } = false;

    [MaxLength(300)]
    public string? SpecimenRejectedReason { get; set; }

    [MaxLength(260)]
    public string? AttachmentPath { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }

    [MaxLength(120)]
    public string? CompletedBy { get; set; }
}

/// <summary>DB-managed laboratory test catalog and tariff.</summary>
public class LabTest
{
    public int Id { get; set; }

    [Required, MaxLength(30)]
    public string Code { get; set; } = string.Empty;

    [Required, MaxLength(120)]
    public string NameEn { get; set; } = string.Empty;

    [Required, MaxLength(120)]
    public string NameAm { get; set; } = string.Empty;

    [MaxLength(60)]
    public string Category { get; set; } = "Laboratory";

    [MaxLength(120)]
    public string? DefaultReferenceRange { get; set; }

    public decimal Price { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public string GetName(bool isAm) => isAm ? NameAm : NameEn;
}

/// <summary>Fallback seed catalog when DB LabTests table is empty.</summary>
public static class LabCatalog
{
    public static readonly IReadOnlyDictionary<string, decimal> Tests = new Dictionary<string, decimal>
    {
        ["CBC (Complete Blood Count)"] = 150m,
        ["Blood Sugar"] = 60m,
        ["Malaria Test"] = 70m,
        ["Urinalysis"] = 80m,
        ["Stool Examination"] = 60m,
        ["X-Ray"] = 300m,
        ["Ultrasound"] = 400m
    };
}
