using System.ComponentModel.DataAnnotations;

namespace HospitalQueueSystem.Models;

public class QueueTicket
{
    public int Id { get; set; }

    [Required, MaxLength(30)]
    public string TicketNumber { get; set; } = string.Empty;

    public int PatientId { get; set; }
    public Patient? Patient { get; set; }

    public int DoctorId { get; set; }
    public Doctor? Doctor { get; set; }

    public int DepartmentId { get; set; }
    public Department? Department { get; set; }

    public int? AppointmentId { get; set; }
    public Appointment? Appointment { get; set; }

    public DateOnly VisitDate { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3));

    public PriorityLevel Priority { get; set; } = PriorityLevel.Normal;
    public QueueStatus Status { get; set; } = QueueStatus.Waiting;
    public bool IsWalkIn { get; set; }

    public CoverageType CoverageType { get; set; } = CoverageType.WithPayment;
    public QueuePaymentStatus PaymentStatus { get; set; } = QueuePaymentStatus.NotRequested;

    /// <summary>Free insurance visits must be verified by reception/insurance staff before billing is bypassed.</summary>
    public bool IsInsuranceVerifiedByStaff { get; set; } = false;

    public static QueuePaymentStatus InitialPaymentStatus(CoverageType coverage) =>
        coverage == CoverageType.WithPayment ? QueuePaymentStatus.NotRequested : QueuePaymentStatus.NotRequired;

    /// <summary>True when treatment must not start/finish until Finance confirms payment or insurance is verified.</summary>
    public bool RequiresPaymentBeforeTreatment =>
        (CoverageType == CoverageType.WithPayment && PaymentStatus != QueuePaymentStatus.Paid) ||
        (CoverageType == CoverageType.FreeInsurance && !IsInsuranceVerifiedByStaff && PaymentStatus != QueuePaymentStatus.Paid);

    [Required, MaxLength(20)]
    public string RoomNumber { get; set; } = string.Empty;

    // Basic triage / vital signs
    [MaxLength(20)]
    public string? BloodPressure { get; set; }

    public decimal? TemperatureC { get; set; }
    public int? PulseBpm { get; set; }
    public int? SpO2 { get; set; }
    public decimal? WeightKg { get; set; }

    // Clinical notes recorded by the doctor during this visit
    [MaxLength(500)]
    public string? Symptoms { get; set; }

    [MaxLength(500)]
    public string? Diagnosis { get; set; }

    [MaxLength(20)]
    public string? Icd10Code { get; set; }

    [MaxLength(1000)]
    public string? AddendumNotes { get; set; }

    public DateTime JoinedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CalledAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    [ConcurrencyCheck]
    public Guid ConcurrencyToken { get; set; } = Guid.NewGuid();
}
