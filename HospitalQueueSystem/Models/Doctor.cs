using System.ComponentModel.DataAnnotations;

namespace HospitalQueueSystem.Models;

public class Doctor
{
    public int Id { get; set; }

    [Required, MaxLength(120)]
    public string FullNameEn { get; set; } = string.Empty;

    [Required, MaxLength(120)]
    public string FullNameAm { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string SpecialtyEn { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string SpecialtyAm { get; set; } = string.Empty;

    [Required, MaxLength(20)]
    public string RoomNumber { get; set; } = string.Empty;

    public int DepartmentId { get; set; }
    public Department? Department { get; set; }

    public bool IsAvailable { get; set; } = true;
    public bool IsActive { get; set; } = true;
    public bool IsOnLeave { get; set; } = false;
    public DateOnly? LeaveStartDate { get; set; }
    public DateOnly? LeaveEndDate { get; set; }

    [MaxLength(200)]
    public string? LeaveReason { get; set; }

    public bool IsQueuePaused { get; set; } = false;

    public int StartHour { get; set; } = 8;
    public int EndHour { get; set; } = 17;

    public ICollection<Appointment> Appointments { get; set; } = new List<Appointment>();
    public ICollection<QueueTicket> QueueTickets { get; set; } = new List<QueueTicket>();
    public ICollection<DoctorSchedule> Schedules { get; set; } = new List<DoctorSchedule>();

    public string GetName(bool isAmharic) => isAmharic ? FullNameAm : FullNameEn;
    public string GetSpecialty(bool isAmharic) => isAmharic ? SpecialtyAm : SpecialtyEn;
}
