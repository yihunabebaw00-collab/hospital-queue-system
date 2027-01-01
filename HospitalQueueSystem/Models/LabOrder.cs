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

    [Required, MaxLength(80)]
    public string TestName { get; set; } = string.Empty;

    [MaxLength(300)]
    public string? ClinicalNote { get; set; }

    public LabOrderStatus Status { get; set; } = LabOrderStatus.Pending;

    [MaxLength(1000)]
    public string? Result { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }

    [MaxLength(120)]
    public string? CompletedBy { get; set; }
}

/// <summary>Sample test list and prices (ETB). Replace with the hospital's real tariff.</summary>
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
