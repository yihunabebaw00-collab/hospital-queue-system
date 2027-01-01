using System.Security.Claims;
using System.Text;
using HospitalQueueSystem.Data;
using HospitalQueueSystem.Hubs;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Controllers;

[Authorize(Roles = "SuperAdmin")]
public class SuperAdminController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly AuthService _auth;
    private readonly LocalizationService _loc;
    private readonly SystemHealthTracker _health;
    private readonly IHubContext<QueueHub> _hub;
    private readonly IWebHostEnvironment _env;

    public SuperAdminController(
        ApplicationDbContext db,
        AuthService auth,
        LocalizationService loc,
        SystemHealthTracker health,
        IHubContext<QueueHub> hub,
        IWebHostEnvironment env)
    {
        _db = db;
        _auth = auth;
        _loc = loc;
        _health = health;
        _hub = hub;
        _env = env;
    }

    private string Actor => User.FindFirstValue(ClaimTypes.Email) ?? "SuperAdmin";

    public async Task<IActionResult> Index(string? auditFilter, string? doctorSearch)
    {
        var vm = await BuildViewModelAsync(auditFilter, doctorSearch);
        return View(vm);
    }

    [HttpGet]
    public async Task<IActionResult> ViewAuditLogs(string? auditFilter, string? doctorSearch)
    {
        var vm = await BuildViewModelAsync(auditFilter, doctorSearch);
        return View(nameof(Index), vm);
    }

    [HttpGet]
    public async Task<IActionResult> DownloadReceivedReport(int deliveryId)
    {
        var delivery = await _db.ReportDeliveries.FirstOrDefaultAsync(rd => rd.Id == deliveryId && rd.RecipientRole == UserRole.SuperAdmin);
        if (delivery == null || string.IsNullOrEmpty(delivery.ContentCsv))
        {
            TempData["Error"] = _loc["ReportNotReadyError"];
            return RedirectToAction(nameof(Index));
        }

        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(delivery.ContentCsv)).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"AuditReport_{delivery.SystemReportId}_{HospitalClock.Today:yyyyMMdd}.csv");
    }

    [HttpGet]
    public async Task<IActionResult> MonitorSystemHealth()
    {
        var health = await GetSystemHealthAsync();
        return Json(health);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateAdminAccount(CreateAdminAccountInput input)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        if (input.Role is not (UserRole.SuperAdmin or UserRole.OperationsAdmin or UserRole.SupportAdmin))
        {
            TempData["Error"] = _loc["InvalidAdminRoleError"];
            return RedirectToAction(nameof(Index));
        }

        if (!AuthService.IsStrongPassword(input.Password))
        {
            TempData["Error"] = _loc.IsAmharic
                ? "የይለፍ ቃሉ ቢያንስ 8 ፊደላት፣ ትልቅ/ትንሽ ፊደል እና ቁጥር መያዝ አለበት።"
                : "Password must be at least 8 characters with uppercase, lowercase, and a number.";
            return RedirectToAction(nameof(Index));
        }

        var email = input.Email.Trim().ToLowerInvariant();
        if (await _db.AppUsers.AnyAsync(u => u.Email.ToLower() == email))
        {
            TempData["Error"] = _loc["EmailAlreadyExists"];
            return RedirectToAction(nameof(Index));
        }

        var user = new AppUser
        {
            FullName = input.FullName.Trim(),
            Email = email,
            PhoneNumber = input.PhoneNumber.Trim(),
            Role = input.Role,
            PreferredLanguage = "en",
            IsActive = true
        };
        user.PasswordHash = _auth.HashPassword(user, input.Password);

        _db.AppUsers.Add(user);
        _db.EventLogs.Add(new EventLog
        {
            EventType = "AdminAccountCreated",
            EntityName = nameof(AppUser),
            DescriptionEn = $"Admin account created: {user.FullName} ({user.Role}) by {Actor}.",
            DescriptionAm = $"የአስተዳዳሪ መለያ ተፈጥሯል: {user.FullName} ({user.Role}) በ {Actor}።",
            TriggeredBy = Actor
        });
        await _db.SaveChangesAsync();

        TempData["Success"] = _loc["AdminAccountCreatedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AssignRolePermissions(int permissionId, bool isGranted, UserRole? role, string? permissionKey, string? descriptionEn, string? descriptionAm)
    {
        if (permissionId > 0)
        {
            var perm = await _db.RolePermissions.FindAsync(permissionId);
            if (perm != null)
            {
                if (perm.Role == UserRole.SuperAdmin && perm.PermissionKey == "AssignRolePermissions" && !isGranted)
                {
                    TempData["Error"] = _loc.IsAmharic ? "ይህን ዋና የSuperAdmin ፈቃድ መሰረዝ አይቻልም።" : "Cannot revoke AssignRolePermissions from SuperAdmin.";
                    return RedirectToAction(nameof(Index));
                }

                perm.IsGranted = isGranted;
                perm.UpdatedBy = Actor;
                perm.UpdatedAt = DateTime.UtcNow;

                _db.EventLogs.Add(new EventLog
                {
                    EventType = "RolePermissionUpdated",
                    EntityName = nameof(RolePermission),
                    EntityId = perm.Id,
                    DescriptionEn = $"Permission {perm.PermissionKey} for {perm.Role} set to {perm.IsGranted}.",
                    DescriptionAm = $"ለ{perm.Role} የ{perm.PermissionKey} ፈቃድ ወደ {perm.IsGranted} ተቀይሯል።",
                    TriggeredBy = Actor
                });
                await _db.SaveChangesAsync();
                TempData["Success"] = _loc["PermissionUpdatedSuccess"];
            }
        }
        else if (role.HasValue && !string.IsNullOrWhiteSpace(permissionKey))
        {
            var key = permissionKey.Trim();
            var existing = await _db.RolePermissions.FirstOrDefaultAsync(rp => rp.Role == role.Value && rp.PermissionKey == key);
            if (existing != null)
            {
                existing.IsGranted = isGranted;
                existing.UpdatedBy = Actor;
                existing.UpdatedAt = DateTime.UtcNow;
            }
            else
            {
                _db.RolePermissions.Add(new RolePermission
                {
                    Role = role.Value,
                    PermissionKey = key,
                    DescriptionEn = string.IsNullOrWhiteSpace(descriptionEn) ? key : descriptionEn.Trim(),
                    DescriptionAm = string.IsNullOrWhiteSpace(descriptionAm) ? key : descriptionAm.Trim(),
                    IsGranted = isGranted,
                    UpdatedBy = Actor,
                    UpdatedAt = DateTime.UtcNow
                });
            }

            _db.EventLogs.Add(new EventLog
            {
                EventType = "RolePermissionAssigned",
                EntityName = nameof(RolePermission),
                DescriptionEn = $"Permission {key} assigned to {role.Value} (Granted={isGranted}).",
                DescriptionAm = $"ለ{role.Value} የ{key} ፈቃድ ተመድቧል።",
                TriggeredBy = Actor
            });
            await _db.SaveChangesAsync();
            TempData["Success"] = _loc["PermissionUpdatedSuccess"];
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(60_000_000)]
    public async Task<IActionResult> UploadHomeSlides(List<IFormFile> slideFiles, string? captionEn, string? captionAm)
    {
        var uploadDir = Path.Combine(_env.WebRootPath, "uploads");
        Directory.CreateDirectory(uploadDir);

        var nextOrder = (await _db.HomeSlides.MaxAsync(s => (int?)s.SortOrder) ?? 0) + 1;
        var added = 0;
        foreach (var file in slideFiles ?? new List<IFormFile>())
        {
            // Strict validation: blocks SVG XSS and checks magic bytes
            if (!await FileValidationHelper.IsValidImageAsync(file, 10_000_000)) continue;

            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            var fileName = $"home_slide_{DateTime.UtcNow:yyyyMMddHHmmssfff}_{Guid.NewGuid():N}{ext}";
            await using (var fs = new FileStream(Path.Combine(uploadDir, fileName), FileMode.Create))
                await file.CopyToAsync(fs);

            _db.HomeSlides.Add(new HomeSlide
            {
                ImagePath = $"/uploads/{fileName}",
                CaptionEn = string.IsNullOrWhiteSpace(captionEn) ? null : captionEn.Trim(),
                CaptionAm = string.IsNullOrWhiteSpace(captionAm) ? null : captionAm.Trim(),
                SortOrder = nextOrder++,
                UploadedBy = Actor,
                UploadedAt = DateTime.UtcNow
            });
            added++;
        }

        if (added > 0)
        {
            await _db.SaveChangesAsync();
            TempData["Success"] = _loc["SlidesUploadedSuccess"];
        }
        else
        {
            TempData["Error"] = _loc["SlidesUploadFailed"];
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteHomeSlide(int id)
    {
        var slide = await _db.HomeSlides.FindAsync(id);
        if (slide != null)
        {
            var physical = Path.Combine(_env.WebRootPath, slide.ImagePath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
            _db.HomeSlides.Remove(slide);
            await _db.SaveChangesAsync();
            try { if (System.IO.File.Exists(physical)) System.IO.File.Delete(physical); } catch { /* ignore */ }
            TempData["Success"] = _loc["SlideDeletedSuccess"];
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateSystemSettings(SystemSetting input, IFormFile? logoFile, IFormFile? showcaseFile)
    {
        var settings = await _db.SystemSettings.FirstOrDefaultAsync();
        if (settings == null)
        {
            settings = new SystemSetting();
            _db.SystemSettings.Add(settings);
        }

        settings.HospitalNameEn = string.IsNullOrWhiteSpace(input.HospitalNameEn) ? settings.HospitalNameEn : input.HospitalNameEn.Trim();
        settings.HospitalNameAm = string.IsNullOrWhiteSpace(input.HospitalNameAm) ? settings.HospitalNameAm : input.HospitalNameAm.Trim();
        settings.MaxQueuePerDoctor = Math.Clamp(input.MaxQueuePerDoctor, 5, 200);
        settings.NoShowTimeoutMinutes = Math.Clamp(input.NoShowTimeoutMinutes, 2, 120);
        settings.ReminderLeadMinutes = Math.Clamp(input.ReminderLeadMinutes, 5, 240);
        settings.DefaultSlotDurationMinutes = Math.Clamp(input.DefaultSlotDurationMinutes, 10, 120);
        settings.AllowWalkIns = input.AllowWalkIns;
        if (input.DefaultConsultationFee > 0)
            settings.DefaultConsultationFee = input.DefaultConsultationFee;

        // Security fix: reject SVG uploads (XSS) & validate image magic bytes
        if (await FileValidationHelper.IsValidImageAsync(logoFile))
        {
            var ext = Path.GetExtension(logoFile!.FileName).ToLowerInvariant();
            var uploadDir = Path.Combine(_env.WebRootPath, "uploads");
            Directory.CreateDirectory(uploadDir);
            var fileName = $"hospital_logo_{DateTime.UtcNow:yyyyMMddHHmmss}{ext}";
            await using var fs = new FileStream(Path.Combine(uploadDir, fileName), FileMode.Create);
            await logoFile.CopyToAsync(fs);
            settings.LogoPath = $"/uploads/{fileName}";
        }

        if (await FileValidationHelper.IsValidImageAsync(showcaseFile, 10_000_000))
        {
            var ext = Path.GetExtension(showcaseFile!.FileName).ToLowerInvariant();
            var uploadDir = Path.Combine(_env.WebRootPath, "uploads");
            Directory.CreateDirectory(uploadDir);
            var fileName = $"hospital_showcase_{DateTime.UtcNow:yyyyMMddHHmmss}{ext}";
            await using var fs = new FileStream(Path.Combine(uploadDir, fileName), FileMode.Create);
            await showcaseFile.CopyToAsync(fs);
            settings.ShowcaseImagePath = $"/uploads/{fileName}";
        }

        if (!string.IsNullOrWhiteSpace(input.MaintenanceMessageEn))
            settings.MaintenanceMessageEn = input.MaintenanceMessageEn.Trim();
        if (!string.IsNullOrWhiteSpace(input.MaintenanceMessageAm))
            settings.MaintenanceMessageAm = input.MaintenanceMessageAm.Trim();
        settings.UpdatedBy = Actor;
        settings.UpdatedAt = DateTime.UtcNow;

        _db.EventLogs.Add(new EventLog
        {
            EventType = "SystemSettingsUpdated",
            EntityName = nameof(SystemSetting),
            DescriptionEn = $"System settings updated (MaxQueue={settings.MaxQueuePerDoctor}, Timeout={settings.NoShowTimeoutMinutes}m, Fee={settings.DefaultConsultationFee:0.00} ETB).",
            DescriptionAm = $"የስርዓት ቅንብሮች ተዘምነዋል (ከፍተኛ ወረፋ={settings.MaxQueuePerDoctor})።",
            TriggeredBy = Actor
        });
        await _db.SaveChangesAsync();

        await _hub.Clients.Group(QueueHub.AuthenticatedGroup).SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "SystemSettingsUpdated",
            messageEn = "Hospital system settings updated.",
            messageAm = "የሆስፒታል የስርዓት ቅንብሮች ተዘምነዋል።"
        });

        TempData["Success"] = _loc["SettingsUpdatedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleMaintenanceMode()
    {
        var settings = await _db.SystemSettings.FirstOrDefaultAsync();
        if (settings == null)
        {
            settings = new SystemSetting();
            _db.SystemSettings.Add(settings);
        }

        settings.MaintenanceMode = !settings.MaintenanceMode;
        settings.UpdatedBy = Actor;
        settings.UpdatedAt = DateTime.UtcNow;

        var msgEn = settings.MaintenanceMode ? "System Maintenance Mode ENABLED by Super Admin." : "System Maintenance Mode DISABLED by Super Admin.";
        var msgAm = settings.MaintenanceMode ? "የስርዓት ጥገና ሁኔታ በሱፐር አድሚን ነቅቷል።" : "የስርዓት ጥገና ሁኔታ በሱፐር አድሚን ተዘግቷል።";

        _db.EventLogs.Add(new EventLog { EventType = "MaintenanceModeToggled", EntityName = nameof(SystemSetting), DescriptionEn = msgEn, DescriptionAm = msgAm, TriggeredBy = Actor });
        await _db.SaveChangesAsync();

        await _hub.Clients.Group(QueueHub.AuthenticatedGroup).SendAsync("ReceiveQueueUpdate", new { eventType = "MaintenanceModeToggled", messageEn = msgEn, messageAm = msgAm });
        TempData["Success"] = settings.MaintenanceMode ? _loc["MaintenanceOnMsg"] : _loc["MaintenanceOffMsg"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BlockSuspiciousUser(int userId, string? reason)
    {
        var user = await _db.AppUsers.FindAsync(userId);
        if (user == null) { TempData["Error"] = _loc["UserNotFoundError"]; return RedirectToAction(nameof(Index)); }
        if (user.Email.Equals(Actor, StringComparison.OrdinalIgnoreCase)) { TempData["Error"] = _loc["CannotBlockSelfError"]; return RedirectToAction(nameof(Index)); }

        user.IsBlocked = !user.IsBlocked;
        user.BlockedReason = user.IsBlocked ? (string.IsNullOrWhiteSpace(reason) ? "Flagged suspicious activity" : reason.Trim()) : null;
        user.BlockedAt = user.IsBlocked ? DateTime.UtcNow : null;

        _db.EventLogs.Add(new EventLog
        {
            EventType = user.IsBlocked ? "UserBlocked" : "UserUnblocked",
            EntityName = nameof(AppUser),
            EntityId = user.Id,
            DescriptionEn = user.IsBlocked ? $"User {user.Email} blocked. Reason: {user.BlockedReason}" : $"User {user.Email} unblocked.",
            DescriptionAm = user.IsBlocked ? $"ተጠቃሚ {user.Email} ታግዷል። ምክንያት: {user.BlockedReason}" : $"የተጠቃሚ {user.Email} እገዳ ተነስቷል።",
            TriggeredBy = Actor
        });
        await _db.SaveChangesAsync();

        TempData["Success"] = user.IsBlocked ? _loc["UserBlockedSuccess"] : _loc["UserUnblockedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestDatabaseBackup(string? notes)
    {
        var backupFileName = await CreateBackupFileAsync(notes);
        TempData["Success"] = $"{_loc["BackupCreatedSuccess"]} ({backupFileName})";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RestoreDatabaseBackup(int id)
    {
        var backup = await _db.DatabaseBackups.FindAsync(id);
        if (backup == null || !System.IO.File.Exists(backup.FilePath))
        {
            TempData["Error"] = _loc["BackupNotFoundError"];
            return RedirectToAction(nameof(Index));
        }

        // Always take a safety pre-restore snapshot first!
        await CreateBackupFileAsync($"Pre-restore safety snapshot before restoring {backup.BackupName}");

        if (_db.Database.GetDbConnection() is Microsoft.Data.Sqlite.SqliteConnection targetConn)
        {
            var wasClosed = targetConn.State != System.Data.ConnectionState.Open;
            if (wasClosed) await targetConn.OpenAsync();
            try
            {
                using var sourceConn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={backup.FilePath};Mode=ReadOnly");
                await sourceConn.OpenAsync();
                sourceConn.BackupDatabase(targetConn);
                await sourceConn.CloseAsync();
                Microsoft.Data.Sqlite.SqliteConnection.ClearPool(sourceConn);
            }
            finally
            {
                if (wasClosed) await targetConn.CloseAsync();
            }

            _db.EventLogs.Add(new EventLog
            {
                EventType = "DatabaseRestored",
                EntityName = nameof(DatabaseBackup),
                EntityId = backup.Id,
                DescriptionEn = $"Database restored from backup {backup.BackupName} by {Actor}.",
                DescriptionAm = $"ዳታቤዙ ከምትኬ {backup.BackupName} በ{Actor} ተመልሷል።",
                TriggeredBy = Actor
            });
            await _db.SaveChangesAsync();
            TempData["Success"] = _loc.IsAmharic ? $"ዳታቤዙ ከ {backup.BackupName} ተመልሷል።" : $"Database restored from {backup.BackupName}.";
        }
        else
        {
            TempData["Error"] = _loc.IsAmharic ? "Restore የሚደገፈው ለSQLite ብቻ ነው።" : "Direct in-app restore is currently supported for SQLite only.";
        }

        return RedirectToAction(nameof(Index));
    }

    private async Task<string> CreateBackupFileAsync(string? notes)
    {
        var backupDir = Path.Combine(_env.ContentRootPath, "Backups");
        Directory.CreateDirectory(backupDir);

        var stamp = HospitalClock.LocalNow.ToString("yyyyMMdd_HHmmss");
        var backupFileName = $"hospital_queue_backup_{stamp}.db";
        var backupPath = Path.Combine(backupDir, backupFileName);

        long sizeBytes = 0;
        if (_db.Database.GetDbConnection() is Microsoft.Data.Sqlite.SqliteConnection sourceConn)
        {
            var wasClosed = sourceConn.State != System.Data.ConnectionState.Open;
            if (wasClosed) await sourceConn.OpenAsync();
            try
            {
                using var destConn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={backupPath}");
                await destConn.OpenAsync();
                sourceConn.BackupDatabase(destConn);
                await destConn.CloseAsync();
                Microsoft.Data.Sqlite.SqliteConnection.ClearPool(destConn);
                sizeBytes = new FileInfo(backupPath).Length;
            }
            finally
            {
                if (wasClosed) await sourceConn.CloseAsync();
            }
        }
        else
        {
            await System.IO.File.WriteAllTextAsync(backupPath, $"Logical DB Snapshot @ {DateTime.UtcNow:O}");
            sizeBytes = new FileInfo(backupPath).Length;
        }

        _db.DatabaseBackups.Add(new DatabaseBackup
        {
            BackupName = backupFileName,
            FilePath = backupPath,
            FileSizeBytes = sizeBytes,
            Status = "Completed",
            Notes = string.IsNullOrWhiteSpace(notes) ? "Manual SuperAdmin backup" : notes.Trim(),
            RequestedBy = Actor,
            CreatedAt = DateTime.UtcNow
        });
        _db.EventLogs.Add(new EventLog
        {
            EventType = "DatabaseBackupCreated",
            EntityName = nameof(DatabaseBackup),
            DescriptionEn = $"Database backup {backupFileName} ({sizeBytes} bytes) created by {Actor}.",
            DescriptionAm = $"የዳታቤዝ ምትኬ {backupFileName} ({sizeBytes} ባይት) በ {Actor} ተፈጥሯል።",
            TriggeredBy = Actor
        });
        await _db.SaveChangesAsync();
        return backupFileName;
    }

    [HttpGet]
    public async Task<IActionResult> DownloadBackup(int id)
    {
        var backup = await _db.DatabaseBackups.FindAsync(id);
        if (backup == null || !System.IO.File.Exists(backup.FilePath))
        {
            TempData["Error"] = _loc["BackupNotFoundError"];
            return RedirectToAction(nameof(Index));
        }

        var bytes = await System.IO.File.ReadAllBytesAsync(backup.FilePath);
        return File(bytes, "application/octet-stream", backup.BackupName);
    }

    private async Task<SuperAdminViewModel> BuildViewModelAsync(string? auditFilter, string? doctorSearch)
    {
        var logsQuery = _db.EventLogs.AsQueryable();
        if (!string.IsNullOrWhiteSpace(auditFilter))
        {
            var f = auditFilter.Trim();
            logsQuery = logsQuery.Where(e => e.EventType.Contains(f) || e.DescriptionEn.Contains(f) || e.DescriptionAm.Contains(f) || e.TriggeredBy.Contains(f));
        }

        var doctorsQuery = _db.Doctors.Include(d => d.Department).AsQueryable();
        if (!string.IsNullOrWhiteSpace(doctorSearch))
        {
            var ds = doctorSearch.Trim().ToLower();
            doctorsQuery = doctorsQuery.Where(d => d.FullNameEn.ToLower().Contains(ds) || d.FullNameAm.ToLower().Contains(ds) || d.SpecialtyEn.ToLower().Contains(ds) || d.RoomNumber.ToLower().Contains(ds));
        }

        var users = await _db.AppUsers.OrderByDescending(u => u.CreatedAt).ToListAsync();

        return new SuperAdminViewModel
        {
            Settings = await _db.SystemSettings.FirstOrDefaultAsync() ?? new SystemSetting(),
            Slides = await _db.HomeSlides.OrderBy(s => s.SortOrder).ThenBy(s => s.Id).ToListAsync(),
            AdminUsers = users.Where(u => u.Role is UserRole.SuperAdmin or UserRole.OperationsAdmin or UserRole.SupportAdmin).ToList(),
            AllUsers = users,
            RolePermissions = await _db.RolePermissions.OrderBy(r => r.Role).ThenBy(r => r.PermissionKey).ToListAsync(),
            AuditLogs = await logsQuery.OrderByDescending(e => e.OccurredAt).Take(80).ToListAsync(),
            Backups = await _db.DatabaseBackups.OrderByDescending(b => b.CreatedAt).Take(20).ToListAsync(),
            Doctors = await doctorsQuery.OrderBy(d => d.FullNameEn).ToListAsync(),
            Referrals = await _db.Referrals.Include(r => r.Patient).Include(r => r.FromDoctor).Include(r => r.ToDoctor).OrderByDescending(r => r.CreatedAt).Take(40).ToListAsync(),
            ReceivedReports = await _db.ReportDeliveries.Where(rd => rd.RecipientRole == UserRole.SuperAdmin).OrderByDescending(rd => rd.DeliveredAt).Take(30).ToListAsync(),
            Health = await GetSystemHealthAsync(),
            AuditFilter = auditFilter,
            DoctorSearch = doctorSearch
        };
    }

    private async Task<SystemHealthSnapshot> GetSystemHealthAsync()
    {
        var dbConnected = await _db.Database.CanConnectAsync();
        var dbPath = Path.Combine(_env.ContentRootPath, "hospital_queue.db");
        long dbSize = System.IO.File.Exists(dbPath) ? new FileInfo(dbPath).Length : 0;
        var proc = System.Diagnostics.Process.GetCurrentProcess();
        var settings = await _db.SystemSettings.FirstOrDefaultAsync();
        var today = HospitalClock.Today;

        return new SystemHealthSnapshot
        {
            DatabaseConnected = dbConnected,
            DatabaseSizeBytes = dbSize,
            MemoryUsedMb = Math.Round(proc.WorkingSet64 / (1024.0 * 1024.0), 1),
            Uptime = DateTime.UtcNow - _health.StartedAtUtc,
            TotalUsers = await _db.AppUsers.CountAsync(),
            BlockedUsers = await _db.AppUsers.CountAsync(u => u.IsBlocked),
            ActiveQueueCount = await _db.QueueTickets.CountAsync(q => q.VisitDate == today && (q.Status == QueueStatus.Waiting || q.Status == QueueStatus.Called || q.Status == QueueStatus.InConsultation)),
            TotalAuditLogs = await _db.EventLogs.CountAsync(),
            TimeoutWorkerLastBeat = _health.TimeoutWorkerLastBeat,
            ReminderWorkerLastBeat = _health.ReminderWorkerLastBeat,
            MaintenanceMode = settings?.MaintenanceMode ?? false
        };
    }
}
