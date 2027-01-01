using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Data;

public static class DbInitializer
{
    private static async Task EnsureColumnAsync(ApplicationDbContext db, string table, string column, string definition)
    {
        var conn = db.Database.GetDbConnection();
        var wasClosed = conn.State != System.Data.ConnectionState.Open;
        if (wasClosed) await conn.OpenAsync();
        try
        {
            var exists = false;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $"PRAGMA table_info(\"{table}\");";
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }
            }

            if (!exists)
            {
                using var alter = conn.CreateCommand();
                alter.CommandText = $"ALTER TABLE \"{table}\" ADD COLUMN \"{column}\" {definition};";
                await alter.ExecuteNonQueryAsync();
            }
        }
        finally
        {
            if (wasClosed) await conn.CloseAsync();
        }
    }

    public static async Task InitializeAsync(ApplicationDbContext db, IConfiguration? config = null, ILogger? logger = null)
    {
        // IMPORTANT: Never call EnsureDeletedAsync()! Preserve all existing hospital data.
        // For production PostgreSQL/SQL Server deployments, replace with EF Core Migrations (`dotnet ef database update`).
        await db.Database.EnsureCreatedAsync();

        // Idempotent upgrades for existing SQLite databases created before new tables/columns were added
        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""HomeSlides"" (
            ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_HomeSlides"" PRIMARY KEY AUTOINCREMENT,
            ""ImagePath"" TEXT NOT NULL,
            ""CaptionEn"" TEXT NULL,
            ""CaptionAm"" TEXT NULL,
            ""SortOrder"" INTEGER NOT NULL,
            ""UploadedBy"" TEXT NOT NULL,
            ""UploadedAt"" TEXT NOT NULL
        );");

        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""LabOrders"" (
            ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_LabOrders"" PRIMARY KEY AUTOINCREMENT,
            ""OrderCode"" TEXT NOT NULL,
            ""QueueTicketId"" INTEGER NOT NULL REFERENCES ""QueueTickets"" (""Id"") ON DELETE CASCADE,
            ""PatientId"" INTEGER NOT NULL REFERENCES ""Patients"" (""Id"") ON DELETE CASCADE,
            ""DoctorId"" INTEGER NOT NULL REFERENCES ""Doctors"" (""Id"") ON DELETE CASCADE,
            ""TestName"" TEXT NOT NULL,
            ""ClinicalNote"" TEXT NULL,
            ""Status"" INTEGER NOT NULL,
            ""Result"" TEXT NULL,
            ""ReferenceRange"" TEXT NULL,
            ""IsAbnormal"" INTEGER NOT NULL DEFAULT 0,
            ""SpecimenRejectedReason"" TEXT NULL,
            ""AttachmentPath"" TEXT NULL,
            ""CreatedAt"" TEXT NOT NULL,
            ""CompletedAt"" TEXT NULL,
            ""CompletedBy"" TEXT NULL
        );");

        await db.Database.ExecuteSqlRawAsync(@"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_LabOrders_OrderCode"" ON ""LabOrders"" (""OrderCode"");");

        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""LabTests"" (
            ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_LabTests"" PRIMARY KEY AUTOINCREMENT,
            ""Code"" TEXT NOT NULL,
            ""NameEn"" TEXT NOT NULL,
            ""NameAm"" TEXT NOT NULL,
            ""Category"" TEXT NOT NULL,
            ""DefaultReferenceRange"" TEXT NULL,
            ""Price"" TEXT NOT NULL,
            ""IsActive"" INTEGER NOT NULL DEFAULT 1,
            ""UpdatedAt"" TEXT NOT NULL
        );");
        await db.Database.ExecuteSqlRawAsync(@"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_LabTests_Code"" ON ""LabTests"" (""Code"");");

        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""StockMovements"" (
            ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_StockMovements"" PRIMARY KEY AUTOINCREMENT,
            ""MedicationId"" INTEGER NOT NULL REFERENCES ""Medications"" (""Id"") ON DELETE CASCADE,
            ""QuantityDelta"" INTEGER NOT NULL,
            ""StockAfter"" INTEGER NOT NULL,
            ""Reason"" TEXT NOT NULL,
            ""BatchNumber"" TEXT NULL,
            ""ExpiryDate"" TEXT NULL,
            ""Notes"" TEXT NULL,
            ""PerformedBy"" TEXT NOT NULL,
            ""OccurredAt"" TEXT NOT NULL
        );");

        // Column upgrades (safe & non-destructive)
        await EnsureColumnAsync(db, "Appointments", "CoverageType", "INTEGER NOT NULL DEFAULT 1");

        await EnsureColumnAsync(db, "AppUsers", "FailedLoginAttempts", "INTEGER NOT NULL DEFAULT 0");
        await EnsureColumnAsync(db, "AppUsers", "LockoutEndUtc", "TEXT NULL");

        await EnsureColumnAsync(db, "Patients", "DateOfBirth", "TEXT NULL");
        await EnsureColumnAsync(db, "Patients", "Gender", "TEXT NULL");
        await EnsureColumnAsync(db, "Patients", "Allergies", "TEXT NULL");
        await EnsureColumnAsync(db, "Patients", "ChronicConditions", "TEXT NULL");
        await EnsureColumnAsync(db, "Patients", "InsuranceProvider", "TEXT NULL");
        await EnsureColumnAsync(db, "Patients", "InsurancePolicyNumber", "TEXT NULL");
        await EnsureColumnAsync(db, "Patients", "IsInsuranceVerified", "INTEGER NOT NULL DEFAULT 0");

        var todayStr = HospitalClock.Today.ToString("yyyy-MM-dd");
        await EnsureColumnAsync(db, "QueueTickets", "VisitDate", $"TEXT NOT NULL DEFAULT '{todayStr}'");
        await EnsureColumnAsync(db, "QueueTickets", "CoverageType", "INTEGER NOT NULL DEFAULT 1");
        await EnsureColumnAsync(db, "QueueTickets", "PaymentStatus", "INTEGER NOT NULL DEFAULT 0");
        await EnsureColumnAsync(db, "QueueTickets", "IsInsuranceVerifiedByStaff", "INTEGER NOT NULL DEFAULT 0");
        await EnsureColumnAsync(db, "QueueTickets", "BloodPressure", "TEXT NULL");
        await EnsureColumnAsync(db, "QueueTickets", "TemperatureC", "TEXT NULL");
        await EnsureColumnAsync(db, "QueueTickets", "PulseBpm", "INTEGER NULL");
        await EnsureColumnAsync(db, "QueueTickets", "SpO2", "INTEGER NULL");
        await EnsureColumnAsync(db, "QueueTickets", "WeightKg", "TEXT NULL");
        await EnsureColumnAsync(db, "QueueTickets", "Symptoms", "TEXT NULL");
        await EnsureColumnAsync(db, "QueueTickets", "Diagnosis", "TEXT NULL");
        await EnsureColumnAsync(db, "QueueTickets", "Icd10Code", "TEXT NULL");
        await EnsureColumnAsync(db, "QueueTickets", "AddendumNotes", "TEXT NULL");
        await EnsureColumnAsync(db, "QueueTickets", "ConcurrencyToken", $"TEXT NOT NULL DEFAULT '{Guid.NewGuid()}'");

        await EnsureColumnAsync(db, "LabOrders", "ReferenceRange", "TEXT NULL");
        await EnsureColumnAsync(db, "LabOrders", "IsAbnormal", "INTEGER NOT NULL DEFAULT 0");
        await EnsureColumnAsync(db, "LabOrders", "SpecimenRejectedReason", "TEXT NULL");
        await EnsureColumnAsync(db, "LabOrders", "AttachmentPath", "TEXT NULL");

        await EnsureColumnAsync(db, "Medications", "BatchNumber", "TEXT NULL");
        await EnsureColumnAsync(db, "Medications", "ExpiryDate", "TEXT NULL");
        await EnsureColumnAsync(db, "Medications", "IsControlledSubstance", "INTEGER NOT NULL DEFAULT 0");
        await EnsureColumnAsync(db, "Medications", "ConcurrencyToken", $"TEXT NOT NULL DEFAULT '{Guid.NewGuid()}'");

        await EnsureColumnAsync(db, "Prescriptions", "QueueTicketId", "INTEGER NULL");
        await EnsureColumnAsync(db, "Prescriptions", "CoveredFree", "INTEGER NOT NULL DEFAULT 0");
        await EnsureColumnAsync(db, "Prescriptions", "DispensedQuantity", "INTEGER NOT NULL DEFAULT 0");
        await EnsureColumnAsync(db, "Prescriptions", "ConcurrencyToken", $"TEXT NOT NULL DEFAULT '{Guid.NewGuid()}'");

        await EnsureColumnAsync(db, "BillingInvoices", "PaymentReference", "TEXT NULL");
        await EnsureColumnAsync(db, "BillingInvoices", "ReasonNote", "TEXT NULL");
        await EnsureColumnAsync(db, "BillingInvoices", "RefundedAt", "TEXT NULL");
        await EnsureColumnAsync(db, "BillingInvoices", "ConcurrencyToken", $"TEXT NOT NULL DEFAULT '{Guid.NewGuid()}'");

        var today = HospitalClock.Today;

        if (!await db.Departments.AnyAsync())
        {
            var departments = new List<Department>
            {
                new() { Code = "MED", NameEn = "Internal Medicine", NameAm = "የውስጥ ደዌ ክፍል", DescriptionEn = "General adult medical consultations and chronic care.", DescriptionAm = "አጠቃላይ የአዋቂዎች ህክምና እና የረጅም ጊዜ ክትትል" },
                new() { Code = "PED", NameEn = "Pediatrics", NameAm = "የህጻናት ህክምና", DescriptionEn = "Infant, child, and adolescent health services.", DescriptionAm = "የጨቅላ እና የህጻናት ጤና አገልግሎት" },
                new() { Code = "CARD", NameEn = "Cardiology", NameAm = "የልብ ህክምና", DescriptionEn = "Heart diagnostics, ECG, and blood pressure management.", DescriptionAm = "የልብ ምርመራ እና የደም ግፊት ክትትል" },
                new() { Code = "DENT", NameEn = "Dental Care", NameAm = "የጥርስ ህክምና", DescriptionEn = "Preventive and restorative dental procedures.", DescriptionAm = "የጥርስ እና የአፍ ጤና አገልግሎት" }
            };
            db.Departments.AddRange(departments);
            await db.SaveChangesAsync();

            var doctors = new List<Doctor>
            {
                new() { FullNameEn = "Dr. Abebe Bikila", FullNameAm = "ዶ/ር አበበ ቢቂላ", SpecialtyEn = "Internal Medicine Specialist", SpecialtyAm = "የውስጥ ደዌ ስፔሻሊስት", RoomNumber = "Room 101", DepartmentId = departments[0].Id, IsAvailable = true, IsActive = true },
                new() { FullNameEn = "Dr. Tigist Haile", FullNameAm = "ዶ/ር ትግስት ኃይሌ", SpecialtyEn = "Pediatrician", SpecialtyAm = "የህጻናት ሐኪም", RoomNumber = "Room 203", DepartmentId = departments[1].Id, IsAvailable = true, IsActive = true },
                new() { FullNameEn = "Dr. Dawit Mekonnen", FullNameAm = "ዶ/ር ዳዊት መኮንን", SpecialtyEn = "Cardiologist", SpecialtyAm = "የልብ ሐኪም", RoomNumber = "Room 305", DepartmentId = departments[2].Id, IsAvailable = true, IsActive = true },
                new() { FullNameEn = "Dr. Sara Tesfaye", FullNameAm = "ዶ/ር ሳራ ተስፋዬ", SpecialtyEn = "Dental Surgeon", SpecialtyAm = "የጥርስ ቀዶ ሐኪም", RoomNumber = "Room 108", DepartmentId = departments[3].Id, IsAvailable = true, IsActive = true }
            };
            db.Doctors.AddRange(doctors);
            await db.SaveChangesAsync();

            var patients = new List<Patient>
            {
                new() { MedicalRecordNumber = "MRN-1001", FullName = "Kebede Tadesse", PhoneNumber = "0911223344", Email = "patient@careflow.et", PreferredLanguage = "am", InsuranceProvider = "CBHI", InsurancePolicyNumber = "CBHI-10045", IsInsuranceVerified = true },
                new() { MedicalRecordNumber = "MRN-1002", FullName = "Hanna Girma", PhoneNumber = "0922334455", Email = "hanna@example.com", PreferredLanguage = "en" },
                new() { MedicalRecordNumber = "MRN-1003", FullName = "Yonas Alemu", PhoneNumber = "0933445566", Email = "yonas@example.com", PreferredLanguage = "am" }
            };
            db.Patients.AddRange(patients);
            await db.SaveChangesAsync();

            var appointments = new List<Appointment>
            {
                new() { ReferenceCode = "APT-1001", PatientId = patients[0].Id, DoctorId = doctors[0].Id, DepartmentId = departments[0].Id, AppointmentDate = today, TimeSlot = "09:00", Reason = "Routine checkup", Status = AppointmentStatus.CheckedIn, CoverageType = CoverageType.FreeInsurance },
                new() { ReferenceCode = "APT-1002", PatientId = patients[1].Id, DoctorId = doctors[1].Id, DepartmentId = departments[1].Id, AppointmentDate = today, TimeSlot = "10:00", Reason = "Pediatric follow-up", Status = AppointmentStatus.Booked, CoverageType = CoverageType.WithPayment },
                new() { ReferenceCode = "APT-1003", PatientId = patients[2].Id, DoctorId = doctors[2].Id, DepartmentId = departments[2].Id, AppointmentDate = today, TimeSlot = "11:00", Reason = "Blood pressure review", Status = AppointmentStatus.CheckedIn, CoverageType = CoverageType.WithPayment }
            };
            db.Appointments.AddRange(appointments);
            await db.SaveChangesAsync();

            var tickets = new List<QueueTicket>
            {
                new() { TicketNumber = "MED-001", VisitDate = today, PatientId = patients[0].Id, DoctorId = doctors[0].Id, DepartmentId = departments[0].Id, AppointmentId = appointments[0].Id, Priority = PriorityLevel.Normal, Status = QueueStatus.InConsultation, CoverageType = CoverageType.FreeInsurance, PaymentStatus = QueuePaymentStatus.NotRequired, IsInsuranceVerifiedByStaff = true, RoomNumber = doctors[0].RoomNumber, JoinedAt = DateTime.UtcNow.AddMinutes(-15), CalledAt = DateTime.UtcNow.AddMinutes(-5) },
                new() { TicketNumber = "CARD-001", VisitDate = today, PatientId = patients[2].Id, DoctorId = doctors[2].Id, DepartmentId = departments[2].Id, AppointmentId = appointments[2].Id, Priority = PriorityLevel.Urgent, Status = QueueStatus.Waiting, CoverageType = CoverageType.WithPayment, PaymentStatus = QueuePaymentStatus.NotRequested, RoomNumber = doctors[2].RoomNumber, JoinedAt = DateTime.UtcNow.AddMinutes(-8) }
            };
            db.QueueTickets.AddRange(tickets);
            await db.SaveChangesAsync();
        }

        if (!await db.LabTests.AnyAsync())
        {
            db.LabTests.AddRange(
                new LabTest { Code = "LAB-CBC", NameEn = "CBC (Complete Blood Count)", NameAm = "ሙሉ የደም ምርመራ (CBC)", Category = "Hematology", DefaultReferenceRange = "WBC 4.5-11.0 / Hgb 12-16", Price = 150m },
                new LabTest { Code = "LAB-FBS", NameEn = "Blood Sugar", NameAm = "የደም ስኳር", Category = "Chemistry", DefaultReferenceRange = "70-110 mg/dL", Price = 60m },
                new LabTest { Code = "LAB-MAL", NameEn = "Malaria Test", NameAm = "የወባ ምርመራ", Category = "Parasitology", DefaultReferenceRange = "Negative", Price = 70m },
                new LabTest { Code = "LAB-URI", NameEn = "Urinalysis", NameAm = "የሽንት ምርመራ", Category = "Microbiology", DefaultReferenceRange = "Normal", Price = 80m },
                new LabTest { Code = "LAB-STL", NameEn = "Stool Examination", NameAm = "የሰገራ ምርመራ", Category = "Parasitology", DefaultReferenceRange = "No OVA/Parasites", Price = 60m },
                new LabTest { Code = "IMG-XRAY", NameEn = "X-Ray", NameAm = "ኤክስሬይ", Category = "Radiology", DefaultReferenceRange = "Physician interpretation", Price = 300m },
                new LabTest { Code = "IMG-US", NameEn = "Ultrasound", NameAm = "አልትራሳውንድ", Category = "Radiology", DefaultReferenceRange = "Physician interpretation", Price = 400m }
            );
            await db.SaveChangesAsync();
        }

        if (!await db.SystemSettings.AnyAsync())
        {
            db.SystemSettings.Add(new SystemSetting
            {
                HospitalNameEn = "Injibara General Hospital (EGH) - Queue & Appointment System",
                HospitalNameAm = "እንጂባራ አጠቃላይ ሆስፒታል - የቀጠሮ እና የታካሚ ወረፋ መቆጣጠሪያ ስርዓት",
                MaintenanceMode = false,
                MaxQueuePerDoctor = 40,
                NoShowTimeoutMinutes = 10,
                ReminderLeadMinutes = 60,
                DefaultSlotDurationMinutes = 30,
                AllowWalkIns = true,
                UpdatedBy = "DbInitializer"
            });
            await db.SaveChangesAsync();
        }

        // Seed password can be overridden via environment variable / appsettings ("SeedSettings:DefaultPassword")
        var defaultSeedPassword = config?["SeedSettings:DefaultPassword"];
        if (string.IsNullOrWhiteSpace(defaultSeedPassword))
        {
            defaultSeedPassword = "Hospital@123";
            logger?.LogWarning("Using default seed password for demo accounts. Change all passwords and set SeedSettings:DefaultPassword in production.");
        }

        if (!await db.AppUsers.AnyAsync())
        {
            var hasher = new PasswordHasher<AppUser>();
            var allSeedDoctors = await db.Doctors.OrderBy(d => d.Id).ToListAsync();
            var firstDoc = allSeedDoctors.FirstOrDefault();
            var secondDoc = allSeedDoctors.Skip(1).FirstOrDefault();
            var firstPatient = await db.Patients.OrderBy(p => p.Id).FirstOrDefaultAsync();

            var seedUsers = new List<AppUser>
            {
                new() { FullName = "System Super Admin", Email = "superadmin@careflow.et", PhoneNumber = "0911000001", Role = UserRole.SuperAdmin, PreferredLanguage = "en", IsActive = true },
                new() { FullName = "Operations Admin", Email = "opsadmin@careflow.et", PhoneNumber = "0911000002", Role = UserRole.OperationsAdmin, PreferredLanguage = "en", IsActive = true },
                new() { FullName = "Support Admin", Email = "support@careflow.et", PhoneNumber = "0911000003", Role = UserRole.SupportAdmin, PreferredLanguage = "en", IsActive = true },
                new() { FullName = "Dr. Abebe Bikila", Email = "dr.abebe@careflow.et", PhoneNumber = "0911000004", Role = UserRole.Doctor, DoctorId = firstDoc?.Id, PreferredLanguage = "am", IsActive = true },
                new() { FullName = "Dr. Tigist Haile", Email = "dr.tigist@careflow.et", PhoneNumber = "0911000007", Role = UserRole.Doctor, DoctorId = secondDoc?.Id, PreferredLanguage = "en", IsActive = true },
                new() { FullName = "Front Desk Reception", Email = "reception@careflow.et", PhoneNumber = "0911000005", Role = UserRole.Receptionist, PreferredLanguage = "am", IsActive = true },
                new() { FullName = "Finance & Billing Officer", Email = "finance@careflow.et", PhoneNumber = "0911000008", Role = UserRole.FinanceOfficer, PreferredLanguage = "en", IsActive = true },
                new() { FullName = "Chief Pharmacist", Email = "pharmacy@careflow.et", PhoneNumber = "0911000009", Role = UserRole.Pharmacist, PreferredLanguage = "en", IsActive = true },
                new() { FullName = "Laboratory Technician", Email = "lab@careflow.et", PhoneNumber = "0911000010", Role = UserRole.LabTechnician, PreferredLanguage = "am", IsActive = true },
                new() { FullName = "Kebede Tadesse", Email = "patient@careflow.et", PhoneNumber = "0911223344", Role = UserRole.Patient, PatientId = firstPatient?.Id, PreferredLanguage = "am", IsActive = true }
            };

            foreach (var u in seedUsers)
                u.PasswordHash = hasher.HashPassword(u, defaultSeedPassword);

            db.AppUsers.AddRange(seedUsers);
            await db.SaveChangesAsync();
        }

        if (!await db.RolePermissions.AnyAsync())
        {
            db.RolePermissions.AddRange(
                new RolePermission { Role = UserRole.SuperAdmin, PermissionKey = "CreateAdminAccount", DescriptionEn = "Create & manage admin accounts", DescriptionAm = "የአስተዳዳሪ መለያዎችን መፍጠር", IsGranted = true },
                new RolePermission { Role = UserRole.SuperAdmin, PermissionKey = "AssignRolePermissions", DescriptionEn = "Assign role permissions", DescriptionAm = "የሚና ፈቃዶችን መመደብ", IsGranted = true },
                new RolePermission { Role = UserRole.SuperAdmin, PermissionKey = "ToggleMaintenanceMode", DescriptionEn = "Toggle system maintenance mode", DescriptionAm = "የስርዓት ጥገና ሁኔታ መቀየር", IsGranted = true },
                new RolePermission { Role = UserRole.SuperAdmin, PermissionKey = "RequestDatabaseBackup", DescriptionEn = "Create, restore & download database backups", DescriptionAm = "የዳታቤዝ ምትኬ መፍጠር እና መመለስ", IsGranted = true },
                new RolePermission { Role = UserRole.SuperAdmin, PermissionKey = "ViewExecutiveAuditReports", DescriptionEn = "View all audit & executive summary reports", DescriptionAm = "ሁሉንም የኦዲት እና ማጠቃለያ ሪፖርቶችን መመልከት", IsGranted = true },
                new RolePermission { Role = UserRole.OperationsAdmin, PermissionKey = "ManageDoctorsAndSchedules", DescriptionEn = "Register doctors, schedules, leave & deactivate", DescriptionAm = "ዶክተሮችን፣ መርሐግብርና ፈቃድ ማስተዳደር", IsGranted = true },
                new RolePermission { Role = UserRole.OperationsAdmin, PermissionKey = "ApproveReferrals", DescriptionEn = "Approve or cancel doctor referrals", DescriptionAm = "የሐኪሞች ሪፈራሎችን ማጽደቅ እና መሰረዝ", IsGranted = true },
                new RolePermission { Role = UserRole.OperationsAdmin, PermissionKey = "ManageAppointmentsAndQueue", DescriptionEn = "Create, reschedule, prioritize & clear queue", DescriptionAm = "ቀጠሮና ወረፋን ማስተዳደር", IsGranted = true },
                new RolePermission { Role = UserRole.SupportAdmin, PermissionKey = "ManageUsers", DescriptionEn = "Create, update, delete & reset user passwords", DescriptionAm = "ተጠቃሚዎችን ማስተዳደር እና የይለፍ ቃል መቀየር", IsGranted = true },
                new RolePermission { Role = UserRole.SupportAdmin, PermissionKey = "ReportsAndNotifications", DescriptionEn = "Request, generate, download reports & notify users", DescriptionAm = "ሪፖርቶችን ማዘጋጀት እና ማሳወቂያ መላክ", IsGranted = true },
                new RolePermission { Role = UserRole.Doctor, PermissionKey = "CallAndConsultPatients", DescriptionEn = "Call next patient, consult, refer & prescribe", DescriptionAm = "ታካሚዎችን መጥራት፣ ምርመራ ማጠናቀቅ፣ ሪፈራል እና ማዘዣ መጻፍ", IsGranted = true },
                new RolePermission { Role = UserRole.FinanceOfficer, PermissionKey = "ManageBillingAndPayments", DescriptionEn = "Issue invoices & process patient payments", DescriptionAm = "ደረሰኝ ማውጣት እና የታካሚ ክፍያዎችን መፈጸም", IsGranted = true },
                new RolePermission { Role = UserRole.Pharmacist, PermissionKey = "DispensePrescriptions", DescriptionEn = "Dispense prescribed medications & track pharmacy stock", DescriptionAm = "የታዘዙ መድኃኒቶችን መስጠት እና ክምችትን መከታተል", IsGranted = true },
                new RolePermission { Role = UserRole.LabTechnician, PermissionKey = "ProcessLabOrders", DescriptionEn = "Process lab orders and enter results", DescriptionAm = "የላብ ትዕዛዞችን መሥራት እና ውጤት ማስገባት", IsGranted = true },
                new RolePermission { Role = UserRole.Receptionist, PermissionKey = "CheckInAndWalkIn", DescriptionEn = "Check-in booked patients & issue walk-in tickets", DescriptionAm = "ታካሚዎችን Check-In ማድረግ", IsGranted = true },
                new RolePermission { Role = UserRole.Patient, PermissionKey = "BookAndTrackQueue", DescriptionEn = "Book appointments & track queue status", DescriptionAm = "ቀጠሮ መያዝ እና ወረፋ መከታተል", IsGranted = true }
            );
            await db.SaveChangesAsync();
        }

        if (!await db.DoctorSchedules.AnyAsync())
        {
            var allDoctors = await db.Doctors.ToListAsync();
            var workDays = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
            foreach (var doc in allDoctors)
            {
                foreach (var day in workDays)
                {
                    db.DoctorSchedules.Add(new DoctorSchedule
                    {
                        DoctorId = doc.Id,
                        DayOfWeek = day,
                        StartTime = "08:30",
                        EndTime = "17:00",
                        SlotDurationMinutes = 30,
                        IsWorkingDay = true
                    });
                }
            }
            await db.SaveChangesAsync();
        }

        if (!await db.Holidays.AnyAsync())
        {
            db.Holidays.Add(new Holiday
            {
                HolidayDate = today.AddDays(14),
                NameEn = "Hospital Annual Maintenance & Staff Day",
                NameAm = "የሆስፒታል ዓመታዊ የእረፍት እና የጥገና ቀን",
                IsRecurring = false,
                CreatedBy = "OperationsAdmin"
            });
            await db.SaveChangesAsync();
        }

        if (!await db.Medications.AnyAsync())
        {
            var exp = today.AddMonths(18);
            var meds = new List<Medication>
            {
                new() { Code = "MED-AMOX", NameEn = "Amoxicillin 500mg", NameAm = "አሞክሲሲሊን 500mg", Unit = "Strip (10 Caps)", UnitPrice = 180m, StockQuantity = 120, ReorderLevel = 20, BatchNumber = "BATCH-AMX-27", ExpiryDate = exp, IsActive = true },
                new() { Code = "MED-PARA", NameEn = "Paracetamol 500mg", NameAm = "ፓራሲታሞል 500mg", Unit = "Pack (20 Tabs)", UnitPrice = 65m, StockQuantity = 250, ReorderLevel = 30, BatchNumber = "BATCH-PCM-27", ExpiryDate = exp, IsActive = true },
                new() { Code = "MED-OMEP", NameEn = "Omeprazole 20mg", NameAm = "ኦሜፕራዞል 20mg", Unit = "Strip (14 Caps)", UnitPrice = 140m, StockQuantity = 90, ReorderLevel = 15, BatchNumber = "BATCH-OMP-27", ExpiryDate = exp, IsActive = true },
                new() { Code = "MED-LOSA", NameEn = "Losartan 50mg", NameAm = "ሎሳርታን 50mg", Unit = "Box (30 Tabs)", UnitPrice = 320m, StockQuantity = 60, ReorderLevel = 12, BatchNumber = "BATCH-LOS-27", ExpiryDate = exp, IsActive = true }
            };
            db.Medications.AddRange(meds);
            await db.SaveChangesAsync();
        }

        if (!await db.EventLogs.AnyAsync())
        {
            db.EventLogs.Add(new EventLog
            {
                EventType = "SystemInitialized",
                EntityName = "System",
                DescriptionEn = "Initial hospital departments, doctors, role accounts, lab catalog, and schedules seeded.",
                DescriptionAm = "የመጀመሪያ የሆስፒታል ክፍሎች፣ ዶክተሮች፣ የሚና መለያዎች፣ የላብ ዝርዝር እና መርሐግብሮች ተዘጋጅተዋል።",
                TriggeredBy = "DbInitializer"
            });
            await db.SaveChangesAsync();
        }
    }
}
