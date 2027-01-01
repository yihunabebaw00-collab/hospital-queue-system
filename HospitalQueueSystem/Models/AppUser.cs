using System.ComponentModel.DataAnnotations;

namespace HospitalQueueSystem.Models;

public class AppUser
{
    public int Id { get; set; }

    [Required, MaxLength(120)]
    public string FullName { get; set; } = string.Empty;

    [Required, MaxLength(150)]
    public string Email { get; set; } = string.Empty;

    [MaxLength(30)]
    public string PhoneNumber { get; set; } = string.Empty;

    [Required]
    public string PasswordHash { get; set; } = string.Empty;

    public UserRole Role { get; set; } = UserRole.Patient;

    [MaxLength(5)]
    public string PreferredLanguage { get; set; } = "en";

    public bool IsActive { get; set; } = true;
    public bool IsBlocked { get; set; } = false;

    [MaxLength(250)]
    public string? BlockedReason { get; set; }
    public DateTime? BlockedAt { get; set; }

    // Brute-force protection
    public int FailedLoginAttempts { get; set; } = 0;
    public DateTime? LockoutEndUtc { get; set; }

    public int? DoctorId { get; set; }
    public Doctor? Doctor { get; set; }

    public int? PatientId { get; set; }
    public Patient? Patient { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAt { get; set; }
}
