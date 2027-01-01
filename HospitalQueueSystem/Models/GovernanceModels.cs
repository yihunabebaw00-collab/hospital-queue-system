using System.ComponentModel.DataAnnotations;

namespace HospitalQueueSystem.Models;

public class RolePermission
{
    public int Id { get; set; }
    public UserRole Role { get; set; }

    [Required, MaxLength(80)]
    public string PermissionKey { get; set; } = string.Empty;

    [MaxLength(200)]
    public string DescriptionEn { get; set; } = string.Empty;

    [MaxLength(200)]
    public string DescriptionAm { get; set; } = string.Empty;

    public bool IsGranted { get; set; } = true;

    [MaxLength(120)]
    public string UpdatedBy { get; set; } = "System";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public string GetDescription(bool isAm) => isAm ? DescriptionAm : DescriptionEn;
}

public class SystemSetting
{
    public int Id { get; set; }

    [Required, MaxLength(180)]
    public string HospitalNameEn { get; set; } = "WELCOME TO Hospital Appointment Booking and Patient Queue Management System";

    [Required, MaxLength(180)]
    public string HospitalNameAm { get; set; } = "እንኳን ወደ ሆስፒታል የቀጠሮ መያዣ እና የታካሚ ወረፋ መቆጣጠሪያ ስርዓት በደህና መጡ";

    public bool MaintenanceMode { get; set; } = false;

    [MaxLength(300)]
    public string MaintenanceMessageEn { get; set; } = "System is currently undergoing scheduled maintenance. Only Super Admins can access portals.";

    [MaxLength(300)]
    public string MaintenanceMessageAm { get; set; } = "ስርዓቱ በጥገና ላይ ነው። በአሁኑ ሰዓት ሱፐር አድሚን ብቻ መግባት ይችላል።";

    public int MaxQueuePerDoctor { get; set; } = 40;
    public int NoShowTimeoutMinutes { get; set; } = 10;
    public int ReminderLeadMinutes { get; set; } = 60;
    public int DefaultSlotDurationMinutes { get; set; } = 30;
    public bool AllowWalkIns { get; set; } = true;
    public decimal DefaultConsultationFee { get; set; } = 250m;

    [MaxLength(260)]
    public string? LogoPath { get; set; }

    [MaxLength(260)]
    public string? ShowcaseImagePath { get; set; }

    [MaxLength(120)]
    public string UpdatedBy { get; set; } = "System";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class DoctorSchedule
{
    public int Id { get; set; }
    public int DoctorId { get; set; }
    public Doctor? Doctor { get; set; }

    public DayOfWeek DayOfWeek { get; set; }

    [Required, MaxLength(10)]
    public string StartTime { get; set; } = "08:30";

    [Required, MaxLength(10)]
    public string EndTime { get; set; } = "17:00";

    public int SlotDurationMinutes { get; set; } = 30;
    public bool IsWorkingDay { get; set; } = true;
}

public class Holiday
{
    public int Id { get; set; }
    public DateOnly HolidayDate { get; set; }

    [Required, MaxLength(120)]
    public string NameEn { get; set; } = string.Empty;

    [Required, MaxLength(120)]
    public string NameAm { get; set; } = string.Empty;

    public bool IsRecurring { get; set; } = false;

    [MaxLength(120)]
    public string CreatedBy { get; set; } = "OperationsAdmin";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public string GetName(bool isAm) => isAm ? NameAm : NameEn;
}

public class DatabaseBackup
{
    public int Id { get; set; }

    [Required, MaxLength(150)]
    public string BackupName { get; set; } = string.Empty;

    [Required, MaxLength(400)]
    public string FilePath { get; set; } = string.Empty;

    public long FileSizeBytes { get; set; }

    [MaxLength(30)]
    public string Status { get; set; } = "Completed";

    [MaxLength(250)]
    public string? Notes { get; set; }

    [MaxLength(120)]
    public string RequestedBy { get; set; } = "SuperAdmin";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class SystemReport
{
    public int Id { get; set; }

    [Required, MaxLength(60)]
    public string ReportType { get; set; } = "DailyAppointments";

    [Required, MaxLength(150)]
    public string TitleEn { get; set; } = string.Empty;

    [Required, MaxLength(150)]
    public string TitleAm { get; set; } = string.Empty;

    public DateOnly DateFrom { get; set; }
    public DateOnly DateTo { get; set; }

    public ReportStatus Status { get; set; } = ReportStatus.Requested;

    public string? ContentCsv { get; set; }
    public string? SummaryText { get; set; }

    [MaxLength(120)]
    public string RequestedBy { get; set; } = "SupportAdmin";

    [MaxLength(120)]
    public string? GeneratedBy { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? GeneratedAt { get; set; }

    public string GetTitle(bool isAm) => isAm ? TitleAm : TitleEn;
}

public class NotificationRecord
{
    public int Id { get; set; }

    [Required, MaxLength(140)]
    public string TitleEn { get; set; } = string.Empty;

    [Required, MaxLength(140)]
    public string TitleAm { get; set; } = string.Empty;

    [Required, MaxLength(500)]
    public string MessageEn { get; set; } = string.Empty;

    [Required, MaxLength(500)]
    public string MessageAm { get; set; } = string.Empty;

    public bool IsBroadcast { get; set; } = true;
    public UserRole? TargetRole { get; set; }
    public int? TargetUserId { get; set; }

    [MaxLength(150)]
    public string? TargetUserEmail { get; set; }

    [MaxLength(40)]
    public string Channel { get; set; } = "InApp+SignalR";

    [MaxLength(120)]
    public string SentBy { get; set; } = "SupportAdmin";
    public DateTime SentAt { get; set; } = DateTime.UtcNow;
    public bool IsRead { get; set; } = false;

    public string GetTitle(bool isAm) => isAm ? TitleAm : TitleEn;
    public string GetMessage(bool isAm) => isAm ? MessageAm : MessageEn;
}

public class HomeSlide
{
    public int Id { get; set; }

    [Required, MaxLength(260)]
    public string ImagePath { get; set; } = string.Empty;

    [MaxLength(200)]
    public string? CaptionEn { get; set; }

    [MaxLength(200)]
    public string? CaptionAm { get; set; }

    public int SortOrder { get; set; }

    [MaxLength(120)]
    public string UploadedBy { get; set; } = "System";
    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
}
