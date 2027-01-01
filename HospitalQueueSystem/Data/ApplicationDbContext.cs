using HospitalQueueSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Data;

public class ApplicationDbContext : DbContext
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options)
    {
    }

    public DbSet<LabOrder> LabOrders => Set<LabOrder>();
    public DbSet<LabTest> LabTests => Set<LabTest>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Doctor> Doctors => Set<Doctor>();
    public DbSet<Patient> Patients => Set<Patient>();
    public DbSet<Appointment> Appointments => Set<Appointment>();
    public DbSet<QueueTicket> QueueTickets => Set<QueueTicket>();
    public DbSet<EventLog> EventLogs => Set<EventLog>();
    public DbSet<AppUser> AppUsers => Set<AppUser>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<DoctorSchedule> DoctorSchedules => Set<DoctorSchedule>();
    public DbSet<Holiday> Holidays => Set<Holiday>();
    public DbSet<DatabaseBackup> DatabaseBackups => Set<DatabaseBackup>();
    public DbSet<SystemReport> SystemReports => Set<SystemReport>();
    public DbSet<NotificationRecord> Notifications => Set<NotificationRecord>();
    public DbSet<Referral> Referrals => Set<Referral>();
    public DbSet<ReportDelivery> ReportDeliveries => Set<ReportDelivery>();
    public DbSet<Medication> Medications => Set<Medication>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<Prescription> Prescriptions => Set<Prescription>();
    public DbSet<BillingInvoice> BillingInvoices => Set<BillingInvoice>();
    public DbSet<ContactMessage> ContactMessages => Set<ContactMessage>();
    public DbSet<HomeSlide> HomeSlides => Set<HomeSlide>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Department>()
            .HasIndex(d => d.Code)
            .IsUnique();

        modelBuilder.Entity<Patient>()
            .HasIndex(p => p.MedicalRecordNumber)
            .IsUnique();

        modelBuilder.Entity<Patient>()
            .HasIndex(p => new { p.PhoneNumber, p.FullName });

        modelBuilder.Entity<Appointment>()
            .HasIndex(a => a.ReferenceCode)
            .IsUnique();

        // Prevent double-booking the same doctor, date, and time slot unless cancelled
        modelBuilder.Entity<Appointment>()
            .HasIndex(a => new { a.DoctorId, a.AppointmentDate, a.TimeSlot })
            .IsUnique()
            .HasFilter("\"Status\" != 3");

        modelBuilder.Entity<QueueTicket>()
            .HasIndex(q => q.TicketNumber)
            .IsUnique();

        modelBuilder.Entity<QueueTicket>()
            .HasIndex(q => new { q.VisitDate, q.DoctorId, q.Status });

        modelBuilder.Entity<QueueTicket>()
            .HasOne(q => q.Appointment)
            .WithOne(a => a.QueueTicket)
            .HasForeignKey<QueueTicket>(q => q.AppointmentId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<LabOrder>()
            .HasIndex(l => l.OrderCode)
            .IsUnique();

        modelBuilder.Entity<LabTest>()
            .HasIndex(t => t.Code)
            .IsUnique();

        modelBuilder.Entity<AppUser>()
            .HasIndex(u => u.Email)
            .IsUnique();

        modelBuilder.Entity<RolePermission>()
            .HasIndex(rp => new { rp.Role, rp.PermissionKey })
            .IsUnique();

        modelBuilder.Entity<DoctorSchedule>()
            .HasIndex(ds => new { ds.DoctorId, ds.DayOfWeek })
            .IsUnique();

        modelBuilder.Entity<Holiday>()
            .HasIndex(h => h.HolidayDate);

        modelBuilder.Entity<Referral>()
            .HasIndex(r => r.ReferenceCode)
            .IsUnique();

        modelBuilder.Entity<Referral>()
            .HasOne(r => r.FromDoctor)
            .WithMany()
            .HasForeignKey(r => r.FromDoctorId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Referral>()
            .HasOne(r => r.ToDoctor)
            .WithMany()
            .HasForeignKey(r => r.ToDoctorId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Referral>()
            .HasOne(r => r.Patient)
            .WithMany()
            .HasForeignKey(r => r.PatientId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ReportDelivery>()
            .HasOne(rd => rd.SystemReport)
            .WithMany()
            .HasForeignKey(rd => rd.SystemReportId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ReportDelivery>()
            .HasOne(rd => rd.RecipientDoctor)
            .WithMany()
            .HasForeignKey(rd => rd.RecipientDoctorId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Medication>()
            .HasIndex(m => m.Code)
            .IsUnique();

        modelBuilder.Entity<StockMovement>()
            .HasOne(sm => sm.Medication)
            .WithMany()
            .HasForeignKey(sm => sm.MedicationId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Prescription>()
            .HasIndex(p => p.PrescriptionCode)
            .IsUnique();

        modelBuilder.Entity<Prescription>()
            .HasOne(p => p.Doctor)
            .WithMany()
            .HasForeignKey(p => p.DoctorId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Prescription>()
            .HasOne(p => p.QueueTicket)
            .WithMany()
            .HasForeignKey(p => p.QueueTicketId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<BillingInvoice>()
            .HasIndex(b => b.InvoiceNumber)
            .IsUnique();

        modelBuilder.Entity<BillingInvoice>()
            .HasOne(b => b.Prescription)
            .WithMany()
            .HasForeignKey(b => b.PrescriptionId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
