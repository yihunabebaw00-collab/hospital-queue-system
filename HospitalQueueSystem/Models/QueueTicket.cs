using System.ComponentModel.DataAnnotations;

namespace HospitalQueueSystem.Models;

public class QueueTicket
{
    public int Id { get; set; }

    [Required, MaxLength(20)]
    public string TicketNumber { get; set; } = string.Empty;

    public int PatientId { get; set; }
    public Patient? Patient { get; set; }

    public int DoctorId { get; set; }
    public Doctor? Doctor { get; set; }

    public int DepartmentId { get; set; }
    public Department? Department { get; set; }

    public int? AppointmentId { get; set; }
    public Appointment? Appointment { get; set; }

    public PriorityLevel Priority { get; set; } = PriorityLevel.Normal;
    public QueueStatus Status { get; set; } = QueueStatus.Waiting;
    public bool IsWalkIn { get; set; }

    public CoverageType CoverageType { get; set; } = CoverageType.FreeInsurance;
    public QueuePaymentStatus PaymentStatus { get; set; } = QueuePaymentStatus.NotRequired;

    public static QueuePaymentStatus InitialPaymentStatus(CoverageType coverage) =>
        coverage == CoverageType.WithPayment ? QueuePaymentStatus.NotRequested : QueuePaymentStatus.NotRequired;

    /// <summary>True when treatment must not start/finish until Finance has confirmed payment.</summary>
    public bool RequiresPaymentBeforeTreatment =>
        CoverageType == CoverageType.WithPayment && PaymentStatus != QueuePaymentStatus.Paid;

    [Required, MaxLength(20)]
    public string RoomNumber { get; set; } = string.Empty;

    // Clinical notes recorded by the doctor during this visit
    [MaxLength(500)]
    public string? Symptoms { get; set; }

    [MaxLength(500)]
    public string? Diagnosis { get; set; }

    public DateTime JoinedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CalledAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}
