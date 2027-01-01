using System.ComponentModel.DataAnnotations;

namespace HospitalQueueSystem.Models;

public class Referral
{
    public int Id { get; set; }

    [Required, MaxLength(30)]
    public string ReferenceCode { get; set; } = string.Empty;

    public int PatientId { get; set; }
    public Patient? Patient { get; set; }

    public int FromDoctorId { get; set; }
    public Doctor? FromDoctor { get; set; }

    public int? ToDoctorId { get; set; }
    public Doctor? ToDoctor { get; set; }

    public ReferralType ReferralType { get; set; } = ReferralType.InternalDoctor;

    [MaxLength(160)]
    public string? TargetFacilityOrSpecialty { get; set; }

    [Required, MaxLength(500)]
    public string Reason { get; set; } = string.Empty;

    public PriorityLevel Priority { get; set; } = PriorityLevel.Normal;

    public ReferralStatus Status { get; set; } = ReferralStatus.Pending;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ReviewedAt { get; set; }

    [MaxLength(120)]
    public string? ReviewedBy { get; set; }

    [MaxLength(300)]
    public string? ReviewNotes { get; set; }
}

public class ReportDelivery
{
    public int Id { get; set; }

    public int SystemReportId { get; set; }
    public SystemReport? SystemReport { get; set; }

    public UserRole RecipientRole { get; set; }

    public int? RecipientDoctorId { get; set; }
    public Doctor? RecipientDoctor { get; set; }

    [Required, MaxLength(160)]
    public string TitleEn { get; set; } = string.Empty;

    [Required, MaxLength(160)]
    public string TitleAm { get; set; } = string.Empty;

    public string? SummaryText { get; set; }

    public string? ContentCsv { get; set; }

    public DateTime DeliveredAt { get; set; } = DateTime.UtcNow;

    public bool IsRead { get; set; } = false;

    public string GetTitle(bool isAm) => isAm ? TitleAm : TitleEn;
}
