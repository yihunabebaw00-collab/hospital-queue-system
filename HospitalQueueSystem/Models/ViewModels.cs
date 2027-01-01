using System.ComponentModel.DataAnnotations;

namespace HospitalQueueSystem.Models;

public class HomeViewModel
{
    public List<Department> Departments { get; set; } = new();
    public List<HomeSlide> Slides { get; set; } = new();
    public SystemSetting Settings { get; set; } = new();
}

public class DepartmentsViewModel
{
    public List<Department> Departments { get; set; } = new();
    public List<Doctor> Doctors { get; set; } = new();
    public string? SelectedSlug { get; set; }
}

public class ContactInput
{
    [Required, MaxLength(80)]
    public string FirstName { get; set; } = string.Empty;

    [Required, MaxLength(80)]
    public string LastName { get; set; } = string.Empty;

    [Required, MaxLength(30)]
    public string Phone { get; set; } = string.Empty;

    [Required, EmailAddress, MaxLength(150)]
    public string Email { get; set; } = string.Empty;

    [Required, MaxLength(1500)]
    public string Message { get; set; } = string.Empty;
}

public class PatientPortalViewModel
{
    public List<Department> Departments { get; set; } = new();
    public List<Doctor> Doctors { get; set; } = new();
    public List<Appointment> Appointments { get; set; } = new();
    public List<QueueTicket> ActiveTickets { get; set; } = new();
    public List<Referral> Referrals { get; set; } = new();
    public List<NotificationRecord> Notifications { get; set; } = new();
    public List<Prescription> Prescriptions { get; set; } = new();
    public List<BillingInvoice> Invoices { get; set; } = new();
    public List<LabOrder> LabOrders { get; set; } = new();
    public List<QueueTicket> PastVisits { get; set; } = new();
    public Patient? PatientProfile { get; set; }
    public string? SearchPhone { get; set; }
    public BookAppointmentInput BookingInput { get; set; } = new();
}

public class BookAppointmentInput
{
    [Required]
    public string FullName { get; set; } = string.Empty;

    [Required]
    public string PhoneNumber { get; set; } = string.Empty;

    [EmailAddress]
    public string? Email { get; set; }

    [Required]
    public int DepartmentId { get; set; }

    [Required]
    public int DoctorId { get; set; }

    [Required]
    public DateOnly AppointmentDate { get; set; } = DateOnly.FromDateTime(DateTime.Today);

    [Required]
    public string TimeSlot { get; set; } = "09:00";

    public string? Reason { get; set; }

    public CoverageType CoverageType { get; set; } = CoverageType.WithPayment;
}

public class DoctorDashboardViewModel
{
    public List<Doctor> Doctors { get; set; } = new();
    public Doctor? SelectedDoctor { get; set; }
    public QueueTicket? CurrentTicket { get; set; }
    public List<QueueTicket> WaitingQueue { get; set; } = new();
    public List<QueueTicket> AwaitingPaymentQueue { get; set; } = new();
    public string? CurrentReason { get; set; }
    public List<LabOrder> LabOrders { get; set; } = new();
    public List<LabOrder> CurrentPatientLabOrders { get; set; } = new();
    public List<Appointment> TodayAppointments { get; set; } = new();
    public List<Patient> DoctorPatients { get; set; } = new();
    public List<Referral> CreatedReferrals { get; set; } = new();
    public List<Referral> IncomingReferrals { get; set; } = new();
    public List<ReportDelivery> MyPerformanceReports { get; set; } = new();
    public List<NotificationRecord> Notifications { get; set; } = new();
    public List<Medication> Medications { get; set; } = new();
    public List<Prescription> CreatedPrescriptions { get; set; } = new();
}

public class CreatePrescriptionInput
{
    [Required]
    public int PatientId { get; set; }

    [Required]
    public int MedicationId { get; set; }

    [Range(1, 100)]
    public int Quantity { get; set; } = 1;

    [Required, MaxLength(120)]
    public string Dosage { get; set; } = string.Empty;

    [MaxLength(300)]
    public string? Instructions { get; set; }
}

public class CreateReferralInput
{
    [Required]
    public int PatientId { get; set; }

    [Required]
    public ReferralType ReferralType { get; set; } = ReferralType.InternalDoctor;

    public int? ToDoctorId { get; set; }

    [MaxLength(160)]
    public string? TargetFacilityOrSpecialty { get; set; }

    [Required, MaxLength(500)]
    public string Reason { get; set; } = string.Empty;

    public PriorityLevel Priority { get; set; } = PriorityLevel.Normal;
}

public class ReceptionistViewModel
{
    public List<Department> Departments { get; set; } = new();
    public List<Doctor> Doctors { get; set; } = new();
    public List<Appointment> PendingCheckIns { get; set; } = new();
    public List<QueueTicket> ActiveQueue { get; set; } = new();
    public WalkInInput WalkIn { get; set; } = new();
}

public class WalkInInput
{
    [Required]
    public string FullName { get; set; } = string.Empty;

    [Required]
    public string PhoneNumber { get; set; } = string.Empty;

    [Required]
    public int DoctorId { get; set; }

    public PriorityLevel Priority { get; set; } = PriorityLevel.Normal;

    public CoverageType CoverageType { get; set; } = CoverageType.WithPayment;
}

public class AdminDashboardViewModel
{
    public List<Department> Departments { get; set; } = new();
    public List<Doctor> Doctors { get; set; } = new();
    public List<EventLog> EventLogs { get; set; } = new();
    public int TotalAppointments { get; set; }
    public int CompletedToday { get; set; }
    public int CancelledToday { get; set; }
    public int NoShowToday { get; set; }
    public double AverageWaitMinutes { get; set; }
    public AddDepartmentInput NewDepartment { get; set; } = new();
    public AddDoctorInput NewDoctor { get; set; } = new();
}

public class AddDepartmentInput
{
    [Required, MaxLength(12)]
    public string Code { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string NameEn { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string NameAm { get; set; } = string.Empty;

    public string DescriptionEn { get; set; } = string.Empty;
    public string DescriptionAm { get; set; } = string.Empty;
}

public class AddDoctorInput
{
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

    [Required]
    public int DepartmentId { get; set; }
}

public class DisplayBoardViewModel
{
    public List<QueueTicket> NowServing { get; set; } = new();
    public List<QueueTicket> UpNext { get; set; } = new();
    public List<Department> Departments { get; set; } = new();
    public string? SelectedDepartmentCode { get; set; }
}

public class ServicesViewModel
{
    public List<Department> Departments { get; set; } = new();
    public List<Doctor> Doctors { get; set; } = new();
    public List<DoctorSchedule> Schedules { get; set; } = new();
    public List<Holiday> UpcomingHolidays { get; set; } = new();
    public List<Medication> AvailableMedications { get; set; } = new();
    public SystemSetting Settings { get; set; } = new();
}

public class LoginInput
{
    [Required, EmailAddress]
    public string Email { get; set; } = string.Empty;

    [Required]
    public string Password { get; set; } = string.Empty;

    public bool RememberMe { get; set; }
    public string? ReturnUrl { get; set; }
}

public class RegisterInput
{
    [Required, MaxLength(120)]
    public string FullName { get; set; } = string.Empty;

    [Required, EmailAddress, MaxLength(150)]
    public string Email { get; set; } = string.Empty;

    [Required, MaxLength(30)]
    public string PhoneNumber { get; set; } = string.Empty;

    [Required, MinLength(8)]
    public string Password { get; set; } = string.Empty;

    [Required, Compare(nameof(Password))]
    public string ConfirmPassword { get; set; } = string.Empty;

    public string PreferredLanguage { get; set; } = "en";
}

public class ChangePasswordInput
{
    [Required]
    public string CurrentPassword { get; set; } = string.Empty;

    [Required, MinLength(8)]
    public string NewPassword { get; set; } = string.Empty;

    [Required, Compare(nameof(NewPassword))]
    public string ConfirmPassword { get; set; } = string.Empty;
}

public class SuperAdminViewModel
{
    public SystemSetting Settings { get; set; } = new();
    public List<HomeSlide> Slides { get; set; } = new();
    public List<AppUser> AdminUsers { get; set; } = new();
    public List<AppUser> AllUsers { get; set; } = new();
    public List<RolePermission> RolePermissions { get; set; } = new();
    public List<EventLog> AuditLogs { get; set; } = new();
    public List<DatabaseBackup> Backups { get; set; } = new();
    public List<Doctor> Doctors { get; set; } = new();
    public List<Referral> Referrals { get; set; } = new();
    public List<ReportDelivery> ReceivedReports { get; set; } = new();
    public SystemHealthSnapshot Health { get; set; } = new();
    public string? AuditFilter { get; set; }
    public string? DoctorSearch { get; set; }
}

public class SystemHealthSnapshot
{
    public bool DatabaseConnected { get; set; }
    public long DatabaseSizeBytes { get; set; }
    public double MemoryUsedMb { get; set; }
    public TimeSpan Uptime { get; set; }
    public int TotalUsers { get; set; }
    public int BlockedUsers { get; set; }
    public int ActiveQueueCount { get; set; }
    public int TotalAuditLogs { get; set; }
    public DateTime? TimeoutWorkerLastBeat { get; set; }
    public DateTime? ReminderWorkerLastBeat { get; set; }
    public bool MaintenanceMode { get; set; }
}

public class CreateAdminAccountInput
{
    [Required, MaxLength(120)]
    public string FullName { get; set; } = string.Empty;

    [Required, EmailAddress, MaxLength(150)]
    public string Email { get; set; } = string.Empty;

    [Required, MaxLength(30)]
    public string PhoneNumber { get; set; } = string.Empty;

    [Required, MinLength(6)]
    public string Password { get; set; } = string.Empty;

    [Required]
    public UserRole Role { get; set; } = UserRole.OperationsAdmin;
}

public class OperationsAdminViewModel
{
    public List<Department> Departments { get; set; } = new();
    public List<Doctor> Doctors { get; set; } = new();
    public List<DoctorSchedule> DoctorSchedules { get; set; } = new();
    public List<Appointment> Appointments { get; set; } = new();
    public List<QueueTicket> ActiveQueue { get; set; } = new();
    public List<Holiday> Holidays { get; set; } = new();
    public List<Patient> Patients { get; set; } = new();
    public List<Referral> Referrals { get; set; } = new();
    public List<ReportDelivery> ReceivedReports { get; set; } = new();
    public List<NotificationRecord> Notifications { get; set; } = new();
    public List<Medication> Medications { get; set; } = new();
    public List<BillingInvoice> RecentInvoices { get; set; } = new();
    public List<LabTest> LabTests { get; set; } = new();
}

public class RegisterDoctorInput
{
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

    [Required]
    public int DepartmentId { get; set; }

    [EmailAddress]
    public string? LoginEmail { get; set; }
    public string? LoginPassword { get; set; }

    [MaxLength(30)]
    public string? PhoneNumber { get; set; }
}

public class SupportAdminViewModel
{
    public List<AppUser> Users { get; set; } = new();
    public List<SystemReport> Reports { get; set; } = new();
    public List<NotificationRecord> Notifications { get; set; } = new();
    public List<Doctor> Doctors { get; set; } = new();
    public List<ContactMessage> ContactMessages { get; set; } = new();
    public string? UserSearch { get; set; }
    public string? RoleFilter { get; set; }
    public string? DoctorSearch { get; set; }
}

public class FinanceDashboardViewModel
{
    public decimal TotalCollected { get; set; }
    public decimal TodayCollected { get; set; }
    public decimal TodayCashCollected { get; set; }
    public decimal TodayCardCollected { get; set; }
    public decimal TodayMobileCollected { get; set; }
    public decimal TodayInsuranceCollected { get; set; }
    public decimal PendingAmount { get; set; }
    public int PaidCount { get; set; }
    public int PendingCount { get; set; }
    public List<BillingInvoice> Invoices { get; set; } = new();
    public List<QueueTicket> ReferredTickets { get; set; } = new();
    public Dictionary<int, BillingInvoice> TicketInvoices { get; set; } = new();
    public decimal DefaultConsultationFee { get; set; } = 250m;
    public List<Patient> Patients { get; set; } = new();
    public List<NotificationRecord> Notifications { get; set; } = new();
    public string? StatusFilter { get; set; }
    public string? Search { get; set; }
}

public class PharmacyDashboardViewModel
{
    public int PendingCount { get; set; }
    public int DispensedTodayCount { get; set; }
    public int LowStockCount { get; set; }
    public List<Prescription> Prescriptions { get; set; } = new();
    public List<Medication> Medications { get; set; } = new();
    public List<BillingInvoice> PharmacyInvoices { get; set; } = new();
    public List<StockMovement> RecentStockMovements { get; set; } = new();
    public List<NotificationRecord> Notifications { get; set; } = new();
    public string? StatusFilter { get; set; }
}

public class SupportCreateUserInput
{
    [Required, MaxLength(120)]
    public string FullName { get; set; } = string.Empty;

    [Required, EmailAddress, MaxLength(150)]
    public string Email { get; set; } = string.Empty;

    [Required, MaxLength(30)]
    public string PhoneNumber { get; set; } = string.Empty;

    [Required, MinLength(6)]
    public string Password { get; set; } = string.Empty;

    public UserRole Role { get; set; } = UserRole.Patient;
    public string PreferredLanguage { get; set; } = "en";
    public int? DoctorId { get; set; }
}
