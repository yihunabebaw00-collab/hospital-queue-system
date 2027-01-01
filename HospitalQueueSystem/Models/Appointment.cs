using System.ComponentModel.DataAnnotations;

namespace HospitalQueueSystem.Models;

public class Appointment
{
    public int Id { get; set; }

    [Required, MaxLength(20)]
    public string ReferenceCode { get; set; } = string.Empty;

    public int PatientId { get; set; }
    public Patient? Patient { get; set; }

    public int DoctorId { get; set; }
    public Doctor? Doctor { get; set; }

    public int DepartmentId { get; set; }
    public Department? Department { get; set; }

    public DateOnly AppointmentDate { get; set; }

    [Required, MaxLength(16)]
    public string TimeSlot { get; set; } = string.Empty;

    [MaxLength(250)]
    public string? Reason { get; set; }

    public AppointmentStatus Status { get; set; } = AppointmentStatus.Booked;
    public CoverageType CoverageType { get; set; } = CoverageType.FreeInsurance;
    public bool ReminderSent { get; set; } = false;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public QueueTicket? QueueTicket { get; set; }
}
