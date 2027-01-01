using System.ComponentModel.DataAnnotations;

namespace HospitalQueueSystem.Models;

public class Patient
{
    public int Id { get; set; }

    [Required, MaxLength(24)]
    public string MedicalRecordNumber { get; set; } = string.Empty;

    [Required, MaxLength(120)]
    public string FullName { get; set; } = string.Empty;

    [Required, MaxLength(30)]
    public string PhoneNumber { get; set; } = string.Empty;

    [MaxLength(120)]
    public string? Email { get; set; }

    public DateOnly? DateOfBirth { get; set; }

    [MaxLength(16)]
    public string? Gender { get; set; }

    // Clinical safety metadata
    [MaxLength(400)]
    public string? Allergies { get; set; }

    [MaxLength(400)]
    public string? ChronicConditions { get; set; }

    // Insurance (CBHI / private) metadata
    [MaxLength(120)]
    public string? InsuranceProvider { get; set; }

    [MaxLength(80)]
    public string? InsurancePolicyNumber { get; set; }

    public bool IsInsuranceVerified { get; set; } = false;

    [MaxLength(5)]
    public string PreferredLanguage { get; set; } = "en";

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<Appointment> Appointments { get; set; } = new List<Appointment>();
    public ICollection<QueueTicket> QueueTickets { get; set; } = new List<QueueTicket>();
}
