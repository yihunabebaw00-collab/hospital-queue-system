using HospitalQueueSystem.Models;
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

    public static async Task InitializeAsync(ApplicationDbContext db)
    {
        var created = await db.Database.EnsureCreatedAsync();
        if (!created)
        {
            // Verify upgraded schema tables exist if an older DB file was present
            var conn = db.Database.GetDbConnection();
            await conn.OpenAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('AppUsers','Referrals','ReportDeliveries','Medications','Prescriptions','BillingInvoices','ContactMessages');";
            var count = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            await conn.CloseAsync();
            if (count < 7)
            {
                await db.Database.EnsureDeletedAsync();
                await db.Database.EnsureCreatedAsync();
            }
        }

        // Ensure the home slideshow table exists on databases created before it was added (keeps existing data)
        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""HomeSlides"" (
            ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_HomeSlides"" PRIMARY KEY AUTOINCREMENT,
            ""ImagePath"" TEXT NOT NULL,
            ""CaptionEn"" TEXT NULL,
            ""CaptionAm"" TEXT NULL,
            ""SortOrder"" INTEGER NOT NULL,
            ""UploadedBy"" TEXT NOT NULL,
            ""UploadedAt"" TEXT NOT NULL
        );");

        // Add the coverage / payment-gate columns on databases created before they existed (keeps existing data)
        await EnsureColumnAsync(db, "Appointments", "CoverageType", "INTEGER NOT NULL DEFAULT 0");
        await EnsureColumnAsync(db, "QueueTickets", "CoverageType", "INTEGER NOT NULL DEFAULT 0");
        await EnsureColumnAsync(db, "QueueTickets", "PaymentStatus", "INTEGER NOT NULL DEFAULT 0");

        // Laboratory and clinical notes (added to existing databases without losing data)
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
            ""CreatedAt"" TEXT NOT NULL,
            ""CompletedAt"" TEXT NULL,
            ""CompletedBy"" TEXT NULL
        );");
        await EnsureColumnAsync(db, "QueueTickets", "Symptoms", "TEXT NULL");
        await EnsureColumnAsync(db, "QueueTickets", "Diagnosis", "TEXT NULL");

        if (!await db.Departments.AnyAsync())
        {
            var departments = new List<Department>
            {
                new()
                {
                    Code = "MED",
                    NameEn = "Internal Medicine",
                    NameAm = "የውስጥ ደዌ ክፍል",
                    DescriptionEn = "General adult medical consultations and chronic care.",
                    DescriptionAm = "አጠቃላይ የአዋቂዎች ህክምና እና የረጅም ጊዜ ክትትል"
                },
                new()
                {
                    Code = "PED",
                    NameEn = "Pediatrics",
                    NameAm = "የህጻናት ህክምና",
                    DescriptionEn = "Infant, child, and adolescent health services.",
                    DescriptionAm = "የጨቅላ እና የህጻናት ጤና አገልግሎት"
                },
                new()
                {
                    Code = "CARD",
                    NameEn = "Cardiology",
                    NameAm = "የልብ ህክምና",
                    DescriptionEn = "Heart diagnostics, ECG, and blood pressure management.",
                    DescriptionAm = "የልብ ምርመራ እና የደም ግፊት ክትትል"
                },
                new()
                {
                    Code = "DENT",
                    NameEn = "Dental Care",
                    NameAm = "የጥርስ ህክምና",
                    DescriptionEn = "Preventive and restorative dental procedures.",
                    DescriptionAm = "የጥርስ እና የአፍ ጤና አገልግሎት"
                }
            };

            db.Departments.AddRange(departments);
            await db.SaveChangesAsync();

            var doctors = new List<Doctor>
            {
                new()
                {
                    FullNameEn = "Dr. Abebe Bikila",
                    FullNameAm = "ዶ/ር አበበ ቢቂላ",
                    SpecialtyEn = "Internal Medicine Specialist",
                    SpecialtyAm = "የውስጥ ደዌ ስፔሻሊስት",
                    RoomNumber = "Room 101",
                    DepartmentId = departments[0].Id,
                    IsAvailable = true,
                    IsActive = true
                },
                new()
                {
                    FullNameEn = "Dr. Tigist Haile",
                    FullNameAm = "ዶ/ር ትግስት ኃይሌ",
                    SpecialtyEn = "Pediatrician",
                    SpecialtyAm = "የህጻናት ሐኪም",
                    RoomNumber = "Room 203",
                    DepartmentId = departments[1].Id,
                    IsAvailable = true,
                    IsActive = true
                },
                new()
                {
                    FullNameEn = "Dr. Dawit Mekonnen",
                    FullNameAm = "ዶ/ር ዳዊት መኮንን",
                    SpecialtyEn = "Cardiologist",
                    SpecialtyAm = "የልብ ሐኪም",
                    RoomNumber = "Room 305",
                    DepartmentId = departments[2].Id,
                    IsAvailable = true,
                    IsActive = true
                },
                new()
                {
                    FullNameEn = "Dr. Sara Tesfaye",
                    FullNameAm = "ዶ/ር ሳራ ተስፋዬ",
                    SpecialtyEn = "Dental Surgeon",
                    SpecialtyAm = "የጥርስ ቀዶ ሐኪም",
                    RoomNumber = "Room 108",
                    DepartmentId = departments[3].Id,
                    IsAvailable = true,
                    IsActive = true
                }
            };

            db.Doctors.AddRange(doctors);
            await db.SaveChangesAsync();

            var patients = new List<Patient>
            {
                new()
                {
                    MedicalRecordNumber = "MRN-1001",
                    FullName = "Kebede Tadesse",
                    PhoneNumber = "0911223344",
                    Email = "patient@careflow.et",
                    PreferredLanguage = "am"
                },
                new()
                {
                    MedicalRecordNumber = "MRN-1002",
                    FullName = "Hanna Girma",
                    PhoneNumber = "0922334455",
                    Email = "hanna@example.com",
                    PreferredLanguage = "en"
                },
                new()
                {
                    MedicalRecordNumber = "MRN-1003",
                    FullName = "Yonas Alemu",
                    PhoneNumber = "0933445566",
                    Email = "yonas@example.com",
                    PreferredLanguage = "am"
                }
            };

            db.Patients.AddRange(patients);
            await db.SaveChangesAsync();

            var today = DateOnly.FromDateTime(DateTime.Today);
            var appointments = new List<Appointment>
            {
                new()
                {
                    ReferenceCode = "APT-1001",
                    PatientId = patients[0].Id,
                    DoctorId = doctors[0].Id,
                    DepartmentId = departments[0].Id,
                    AppointmentDate = today,
                    TimeSlot = "09:00",
                    Reason = "Routine checkup",
                    Status = AppointmentStatus.CheckedIn
                },
                new()
                {
                    ReferenceCode = "APT-1002",
                    PatientId = patients[1].Id,
                    DoctorId = doctors[1].Id,
                    DepartmentId = departments[1].Id,
                    AppointmentDate = today,
                    TimeSlot = "10:00",
                    Reason = "Pediatric follow-up",
                    Status = AppointmentStatus.Booked
                },
                new()
                {
                    ReferenceCode = "APT-1003",
                    PatientId = patients[2].Id,
                    DoctorId = doctors[2].Id,
                    DepartmentId = departments[2].Id,
                    AppointmentDate = today,
                    TimeSlot = "11:00",
                    Reason = "Blood pressure review",
                    Status = AppointmentStatus.CheckedIn
                }
            };

            db.Appointments.AddRange(appointments);
            await db.SaveChangesAsync();

            var tickets = new List<QueueTicket>
            {
                new()
                {
                    TicketNumber = "MED-001",
                    PatientId = patients[0].Id,
                    DoctorId = doctors[0].Id,
                    DepartmentId = departments[0].Id,
                    AppointmentId = appointments[0].Id,
                    Priority = PriorityLevel.Normal,
                    Status = QueueStatus.InConsultation,
                    IsWalkIn = false,
                    RoomNumber = doctors[0].RoomNumber,
                    JoinedAt = DateTime.UtcNow.AddMinutes(-15),
                    CalledAt = DateTime.UtcNow.AddMinutes(-5)
                },
                new()
                {
                    TicketNumber = "CARD-001",
                    PatientId = patients[2].Id,
                    DoctorId = doctors[2].Id,
                    DepartmentId = departments[2].Id,
                    AppointmentId = appointments[2].Id,
                    Priority = PriorityLevel.Urgent,
                    Status = QueueStatus.Waiting,
                    IsWalkIn = false,
                    RoomNumber = doctors[2].RoomNumber,
                    JoinedAt = DateTime.UtcNow.AddMinutes(-8)
                }
            };

            db.QueueTickets.AddRange(tickets);
            await db.SaveChangesAsync();
        }

        if (!await db.SystemSettings.AnyAsync())
        {
            db.SystemSettings.Add(new SystemSetting
            {
                HospitalNameEn = "WELCOME TO Hospital Appointment Booking and Patient Queue Management System",
                HospitalNameAm = "እንኳን ወደ ሆስፒታል የቀጠሮ መያዣ እና የታካሚ ወረፋ መቆጣጠሪያ ስርዓት በደህና መጡ",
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

        if (!await db.AppUsers.AnyAsync())
        {
            var hasher = new PasswordHasher<AppUser>();
            var allSeedDoctors = await db.Doctors.OrderBy(d => d.Id).ToListAsync();
            var firstDoc = allSeedDoctors.FirstOrDefault();
            var secondDoc = allSeedDoctors.Skip(1).FirstOrDefault();
            var firstPatient = await db.Patients.OrderBy(p => p.Id).FirstOrDefaultAsync();

            var seedUsers = new List<AppUser>
            {
                new()
                {
                    FullName = "System Super Admin",
                    Email = "superadmin@careflow.et",
                    PhoneNumber = "0911000001",
                    Role = UserRole.SuperAdmin,
                    PreferredLanguage = "en",
                    IsActive = true
                },
                new()
                {
                    FullName = "Operations Admin",
                    Email = "opsadmin@careflow.et",
                    PhoneNumber = "0911000002",
                    Role = UserRole.OperationsAdmin,
                    PreferredLanguage = "en",
                    IsActive = true
                },
                new()
                {
                    FullName = "Support Admin",
                    Email = "support@careflow.et",
                    PhoneNumber = "0911000003",
                    Role = UserRole.SupportAdmin,
                    PreferredLanguage = "en",
                    IsActive = true
                },
                new()
                {
                    FullName = "Dr. Abebe Bikila",
                    Email = "dr.abebe@careflow.et",
                    PhoneNumber = "0911000004",
                    Role = UserRole.Doctor,
                    DoctorId = firstDoc?.Id,
                    PreferredLanguage = "am",
                    IsActive = true
                },
                new()
                {
                    FullName = "Dr. Tigist Haile",
                    Email = "dr.tigist@careflow.et",
                    PhoneNumber = "0911000007",
                    Role = UserRole.Doctor,
                    DoctorId = secondDoc?.Id,
                    PreferredLanguage = "en",
                    IsActive = true
                },
                new()
                {
                    FullName = "Front Desk Reception",
                    Email = "reception@careflow.et",
                    PhoneNumber = "0911000005",
                    Role = UserRole.Receptionist,
                    PreferredLanguage = "am",
                    IsActive = true
                },
                new()
                {
                    FullName = "Finance & Billing Officer",
                    Email = "finance@careflow.et",
                    PhoneNumber = "0911000008",
                    Role = UserRole.FinanceOfficer,
                    PreferredLanguage = "en",
                    IsActive = true
                },
                new()
                {
                    FullName = "Chief Pharmacist",
                    Email = "pharmacy@careflow.et",
                    PhoneNumber = "0911000009",
                    Role = UserRole.Pharmacist,
                    PreferredLanguage = "en",
                    IsActive = true
                },
                new()
                {
                    FullName = "Kebede Tadesse",
                    Email = "patient@careflow.et",
                    PhoneNumber = "0911223344",
                    Role = UserRole.Patient,
                    PatientId = firstPatient?.Id,
                    PreferredLanguage = "am",
                    IsActive = true
                }
            };

            foreach (var u in seedUsers)
            {
                u.PasswordHash = hasher.HashPassword(u, "Hospital@123");
            }

            db.AppUsers.AddRange(seedUsers);
            await db.SaveChangesAsync();
        }

        // Demo lab account, also added to existing databases
        if (!await db.AppUsers.AnyAsync(u => u.Email == "lab@careflow.et"))
        {
            var labUser = new AppUser
            {
                FullName = "Laboratory Technician",
                Email = "lab@careflow.et",
                PhoneNumber = "0911000010",
                Role = UserRole.LabTechnician,
                PreferredLanguage = "am",
                IsActive = true
            };
            labUser.PasswordHash = new PasswordHasher<AppUser>().HashPassword(labUser, "Hospital@123");
            db.AppUsers.Add(labUser);
            await db.SaveChangesAsync();
        }

        if (!await db.RolePermissions.AnyAsync())
        {
            var perms = new List<RolePermission>
            {
                new() { Role = UserRole.SuperAdmin, PermissionKey = "CreateAdminAccount", DescriptionEn = "Create & manage admin accounts", DescriptionAm = "የአስተዳዳሪ መለያዎችን መፍጠር", IsGranted = true },
                new() { Role = UserRole.SuperAdmin, PermissionKey = "AssignRolePermissions", DescriptionEn = "Assign role permissions", DescriptionAm = "የሚና ፈቃዶችን መመደብ", IsGranted = true },
                new() { Role = UserRole.SuperAdmin, PermissionKey = "ToggleMaintenanceMode", DescriptionEn = "Toggle system maintenance mode", DescriptionAm = "የስርዓት ጥገና ሁኔታ መቀየር", IsGranted = true },
                new() { Role = UserRole.SuperAdmin, PermissionKey = "RequestDatabaseBackup", DescriptionEn = "Create & download database backups", DescriptionAm = "የዳታቤዝ ምትኬ መፍጠር", IsGranted = true },
                new() { Role = UserRole.OperationsAdmin, PermissionKey = "ManageDoctorsAndSchedules", DescriptionEn = "Register doctors, schedules, leave & deactivate", DescriptionAm = "ዶክተሮችን፣ መርሐግብርና ፈቃድ ማስተዳደር", IsGranted = true },
                new() { Role = UserRole.OperationsAdmin, PermissionKey = "ApproveReferrals", DescriptionEn = "Approve or cancel doctor referrals", DescriptionAm = "የሐኪሞች ሪፈራሎችን ማጽደቅ እና መሰረዝ", IsGranted = true },
                new() { Role = UserRole.OperationsAdmin, PermissionKey = "ManageAppointmentsAndQueue", DescriptionEn = "Create, reschedule, prioritize & clear queue", DescriptionAm = "ቀጠሮና ወረፋን ማስተዳደር", IsGranted = true },
                new() { Role = UserRole.SupportAdmin, PermissionKey = "ManageUsers", DescriptionEn = "Create, update, delete & reset user passwords", DescriptionAm = "ተጠቃሚዎችን ማስተዳደር እና የይለፍ ቃል መቀየር", IsGranted = true },
                new() { Role = UserRole.SupportAdmin, PermissionKey = "ReportsAndNotifications", DescriptionEn = "Request, generate, download reports & notify users", DescriptionAm = "ሪፖርቶችን ማዘጋጀት እና ማሳወቂያ መላክ", IsGranted = true },
                new() { Role = UserRole.Doctor, PermissionKey = "CallAndConsultPatients", DescriptionEn = "Call next patient, consult, refer & prescribe", DescriptionAm = "ታካሚዎችን መጥራት፣ ምርመራ ማጠናቀቅ፣ ሪፈራል እና ማዘዣ መጻፍ", IsGranted = true },
                new() { Role = UserRole.SuperAdmin, PermissionKey = "ViewExecutiveAuditReports", DescriptionEn = "View all audit & executive summary reports", DescriptionAm = "ሁሉንም የኦዲት እና ማጠቃለያ ሪፖርቶችን መመልከት", IsGranted = true },
                new() { Role = UserRole.FinanceOfficer, PermissionKey = "ManageBillingAndPayments", DescriptionEn = "Issue invoices & process patient payments", DescriptionAm = "ደረሰኝ ማውጣት እና የታካሚ ክፍያዎችን መፈጸም", IsGranted = true },
                new() { Role = UserRole.Pharmacist, PermissionKey = "DispensePrescriptions", DescriptionEn = "Dispense prescribed medications & track pharmacy stock", DescriptionAm = "የታዘዙ መድኃኒቶችን መስጠት እና ክምችትን መከታተል", IsGranted = true },
                new() { Role = UserRole.Receptionist, PermissionKey = "CheckInAndWalkIn", DescriptionEn = "Check-in booked patients & issue walk-in tickets", DescriptionAm = "ታካሚዎችን Check-In ማድረግ", IsGranted = true },
                new() { Role = UserRole.Patient, PermissionKey = "BookAndTrackQueue", DescriptionEn = "Book appointments & track queue status", DescriptionAm = "ቀጠሮ መያዝ እና ወረፋ መከታተል", IsGranted = true }
            };
            db.RolePermissions.AddRange(perms);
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
                HolidayDate = DateOnly.FromDateTime(DateTime.Today.AddDays(14)),
                NameEn = "Hospital Annual Maintenance & Staff Day",
                NameAm = "የሆስፒታል ዓመታዊ የእረፍት እና የጥገና ቀን",
                IsRecurring = false,
                CreatedBy = "OperationsAdmin"
            });
            await db.SaveChangesAsync();
        }

        if (!await db.Notifications.AnyAsync())
        {
            db.Notifications.Add(new NotificationRecord
            {
                TitleEn = "Welcome to Hospital Appointment Booking & Queue System",
                TitleAm = "እንኳን ወደ ሆስፒታል ቀጠሮ እና የወረፋ ስርዓት በደህና መጡ",
                MessageEn = "Patients can now register, book appointments, and track live queue positions in English and አማርኛ.",
                MessageAm = "ታካሚዎች አሁን መመዝገብ፣ ቀጠሮ መያዝ እና የወረፋ ሁኔታቸውን በእንግሊዝኛ እና በአማርኛ መከታተል ይችላሉ።",
                IsBroadcast = true,
                Channel = "InApp+SignalR",
                SentBy = "SupportAdmin"
            });
            await db.SaveChangesAsync();
        }

        if (!await db.Medications.AnyAsync())
        {
            var meds = new List<Medication>
            {
                new() { Code = "MED-AMOX", NameEn = "Amoxicillin 500mg", NameAm = "አሞክሲሲሊን 500mg", Unit = "Strip (10 Caps)", UnitPrice = 180m, StockQuantity = 120, ReorderLevel = 20, IsActive = true },
                new() { Code = "MED-PARA", NameEn = "Paracetamol 500mg", NameAm = "ፓራሲታሞል 500mg", Unit = "Pack (20 Tabs)", UnitPrice = 65m, StockQuantity = 250, ReorderLevel = 30, IsActive = true },
                new() { Code = "MED-OMEP", NameEn = "Omeprazole 20mg", NameAm = "ኦሜፕራዞል 20mg", Unit = "Strip (14 Caps)", UnitPrice = 140m, StockQuantity = 90, ReorderLevel = 15, IsActive = true },
                new() { Code = "MED-LOSA", NameEn = "Losartan 50mg", NameAm = "ሎሳርታን 50mg", Unit = "Box (30 Tabs)", UnitPrice = 320m, StockQuantity = 60, ReorderLevel = 12, IsActive = true }
            };
            db.Medications.AddRange(meds);
            await db.SaveChangesAsync();

            var pat = await db.Patients.OrderBy(p => p.Id).FirstOrDefaultAsync();
            var doc = await db.Doctors.OrderBy(d => d.Id).FirstOrDefaultAsync();
            if (pat != null && doc != null)
            {
                var rx = new Prescription
                {
                    PrescriptionCode = "RX-1001",
                    PatientId = pat.Id,
                    DoctorId = doc.Id,
                    MedicationId = meds[0].Id,
                    Quantity = 2,
                    Dosage = "1 capsule every 8 hours for 7 days",
                    Instructions = "Take after meals",
                    Status = PrescriptionStatus.Pending
                };
                db.Prescriptions.Add(rx);
                await db.SaveChangesAsync();

                db.BillingInvoices.AddRange(
                    new BillingInvoice
                    {
                        InvoiceNumber = "INV-1001",
                        PatientId = pat.Id,
                        Category = InvoiceCategory.Consultation,
                        Description = "Internal Medicine Consultation (APT-1001)",
                        Amount = 250m,
                        Status = InvoiceStatus.Paid,
                        PaymentMethod = PaymentMethod.Cash,
                        RelatedReferenceCode = "APT-1001",
                        CreatedBy = "System",
                        PaidAt = DateTime.UtcNow.AddMinutes(-20),
                        ProcessedBy = "finance@careflow.et"
                    },
                    new BillingInvoice
                    {
                        InvoiceNumber = "INV-1002",
                        PatientId = pat.Id,
                        Category = InvoiceCategory.Pharmacy,
                        Description = "Amoxicillin 500mg x2 (RX-1001)",
                        Amount = 360m,
                        Status = InvoiceStatus.Pending,
                        RelatedReferenceCode = rx.PrescriptionCode,
                        PrescriptionId = rx.Id,
                        CreatedBy = "System"
                    }
                );
                await db.SaveChangesAsync();
            }
        }

        if (!await db.EventLogs.AnyAsync())
        {
            db.EventLogs.Add(new EventLog
            {
                EventType = "SystemInitialized",
                EntityName = "System",
                DescriptionEn = "Initial hospital departments, doctors, role accounts, schedules, and queue tickets seeded.",
                DescriptionAm = "የመጀመሪያ የሆስፒታል ክፍሎች፣ ዶክተሮች፣ የሚና መለያዎች፣ መርሐግብሮች እና የወረፋ ትኬቶች ተዘጋጅተዋል።",
                TriggeredBy = "DbInitializer"
            });
            await db.SaveChangesAsync();
        }
    }
}
