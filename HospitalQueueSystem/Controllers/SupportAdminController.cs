using System.Security.Claims;
using System.Text;
using HospitalQueueSystem.Data;
using HospitalQueueSystem.Events;
using HospitalQueueSystem.Hubs;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Controllers;

[Authorize(Roles = "SupportAdmin")]
public class SupportAdminController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly AuthService _auth;
    private readonly HospitalEventEmitter _emitter;
    private readonly ReportGenerator _reportGenerator;
    private readonly LocalizationService _loc;
    private readonly IHubContext<QueueHub> _hub;

    public SupportAdminController(
        ApplicationDbContext db,
        AuthService auth,
        HospitalEventEmitter emitter,
        ReportGenerator reportGenerator,
        LocalizationService loc,
        IHubContext<QueueHub> hub)
    {
        _db = db;
        _auth = auth;
        _emitter = emitter;
        _reportGenerator = reportGenerator;
        _loc = loc;
        _hub = hub;
    }

    private string Actor => User.FindFirstValue(ClaimTypes.Email) ?? "SupportAdmin";

    public async Task<IActionResult> Index(string? search, string? roleFilter, string? doctorSearch)
    {
        var vm = await BuildViewModelAsync(search, roleFilter, doctorSearch);
        return View(vm);
    }

    [HttpGet]
    public async Task<IActionResult> SearchUsers(string? search, string? roleFilter, string? doctorSearch)
    {
        var vm = await BuildViewModelAsync(search, roleFilter, doctorSearch);
        return View(nameof(Index), vm);
    }

    [HttpGet]
    public async Task<IActionResult> ViewNotificationHistory()
    {
        var vm = await BuildViewModelAsync(null, null, null);
        return View(nameof(Index), vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateUser(SupportCreateUserInput input)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var email = input.Email.Trim().ToLowerInvariant();
        if (await _db.AppUsers.AnyAsync(u => u.Email.ToLower() == email))
        {
            TempData["Error"] = _loc["EmailAlreadyExists"];
            return RedirectToAction(nameof(Index));
        }

        // SupportAdmin handles non-admin users only (SuperAdmin handles Admin accounts — zero overlap)
        var targetRole = input.Role;
        if (targetRole is UserRole.SuperAdmin or UserRole.OperationsAdmin or UserRole.SupportAdmin)
            targetRole = UserRole.Patient;

        var user = new AppUser
        {
            FullName = input.FullName.Trim(),
            Email = email,
            PhoneNumber = input.PhoneNumber.Trim(),
            Role = targetRole,
            PreferredLanguage = input.PreferredLanguage == "am" ? "am" : "en",
            IsActive = true
        };
        user.PasswordHash = _auth.HashPassword(user, input.Password);

        _db.AppUsers.Add(user);
        _db.EventLogs.Add(new EventLog
        {
            EventType = "UserCreated",
            EntityName = nameof(AppUser),
            DescriptionEn = $"User created: {user.FullName} ({user.Email}, {user.Role}).",
            DescriptionAm = $"ተጠቃሚ ተፈጥሯል: {user.FullName} ({user.Email})።",
            TriggeredBy = Actor
        });
        await _db.SaveChangesAsync();

        TempData["Success"] = _loc["UserCreatedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateUser(int userId, string fullName, string phoneNumber, UserRole role, string preferredLanguage, bool isActive)
    {
        var user = await _db.AppUsers.FindAsync(userId);
        if (user == null)
        {
            TempData["Error"] = _loc["UserNotFoundError"];
            return RedirectToAction(nameof(Index));
        }

        if (user.Role is UserRole.SuperAdmin or UserRole.OperationsAdmin or UserRole.SupportAdmin)
        {
            TempData["Error"] = _loc["CannotDeleteProtectedUserError"];
            return RedirectToAction(nameof(Index));
        }

        user.FullName = string.IsNullOrWhiteSpace(fullName) ? user.FullName : fullName.Trim();
        user.PhoneNumber = string.IsNullOrWhiteSpace(phoneNumber) ? user.PhoneNumber : phoneNumber.Trim();
        if (role is not (UserRole.SuperAdmin or UserRole.OperationsAdmin or UserRole.SupportAdmin))
            user.Role = role;
        user.PreferredLanguage = preferredLanguage == "am" ? "am" : "en";
        user.IsActive = isActive;

        _db.EventLogs.Add(new EventLog
        {
            EventType = "UserUpdated",
            EntityName = nameof(AppUser),
            EntityId = user.Id,
            DescriptionEn = $"User {user.Email} updated (Role={user.Role}, Active={user.IsActive}).",
            DescriptionAm = $"የተጠቃሚ {user.Email} መረጃ ተዘምኗል።",
            TriggeredBy = Actor
        });
        await _db.SaveChangesAsync();

        TempData["Success"] = _loc["UserUpdatedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteUser(int userId)
    {
        var user = await _db.AppUsers.FindAsync(userId);
        if (user == null)
        {
            TempData["Error"] = _loc["UserNotFoundError"];
            return RedirectToAction(nameof(Index));
        }

        if (user.Email.Equals(Actor, StringComparison.OrdinalIgnoreCase) ||
            user.Role is UserRole.SuperAdmin or UserRole.OperationsAdmin or UserRole.SupportAdmin)
        {
            TempData["Error"] = _loc["CannotDeleteProtectedUserError"];
            return RedirectToAction(nameof(Index));
        }

        _db.AppUsers.Remove(user);
        _db.EventLogs.Add(new EventLog
        {
            EventType = "UserDeleted",
            EntityName = nameof(AppUser),
            DescriptionEn = $"User {user.Email} deleted by {Actor}.",
            DescriptionAm = $"ተጠቃሚ {user.Email} በ {Actor} ተሰርዟል።",
            TriggeredBy = Actor
        });
        await _db.SaveChangesAsync();

        TempData["Success"] = _loc["UserDeletedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetUserPassword(int userId, string newPassword)
    {
        var user = await _db.AppUsers.FindAsync(userId);
        if (user == null || string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 6)
        {
            TempData["Error"] = _loc["InvalidPasswordResetError"];
            return RedirectToAction(nameof(Index));
        }

        if (user.Role == UserRole.SuperAdmin)
        {
            TempData["Error"] = _loc["CannotDeleteProtectedUserError"];
            return RedirectToAction(nameof(Index));
        }

        user.PasswordHash = _auth.HashPassword(user, newPassword);
        _db.EventLogs.Add(new EventLog
        {
            EventType = "PasswordReset",
            EntityName = nameof(AppUser),
            EntityId = user.Id,
            DescriptionEn = $"Password reset for {user.Email} by {Actor}.",
            DescriptionAm = $"የ{user.Email} የይለፍ ቃል በ {Actor} ተቀይሯል።",
            TriggeredBy = Actor
        });
        await _db.SaveChangesAsync();

        TempData["Success"] = _loc["PasswordResetSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestReport(string reportType, DateOnly dateFrom, DateOnly dateTo)
    {
        var normalizedType = string.IsNullOrWhiteSpace(reportType) ? "DoctorPerformance" : reportType.Trim();
        var (titleEn, titleAm) = normalizedType switch
        {
            "DoctorPerformance" => ("Doctor Performance Report", "የሐኪም አፈጻጸም ሪፖርት"),
            "Appointments" => ("Appointments Report", "የቀጠሮ ሪፖርት"),
            "NoShowRate" => ("No-Show Rate Report", "የno-show መጠን ሪፖርት"),
            "AverageWaitingTime" => ("Average Waiting Time Report", "አማካይ የጥበቃ ጊዜ ሪፖርት"),
            "FinanceReport" => ("Finance Revenue Report", "የፋይናንስ ገቢ ሪፖርት"),
            "PharmacyReport" => ("Pharmacy Dispensing & Stock Report", "የፋርማሲ እና ክምችት ሪፖርት"),
            "QueuePerformance" => ("Average Waiting Time Report", "አማካይ የጥበቃ ጊዜ ሪፖርት"),
            "DoctorUtilization" => ("Doctor Performance Report", "የሐኪም አፈጻጸም ሪፖርት"),
            _ => ("Appointments Report", "የቀጠሮ ሪፖርት")
        };

        var report = new SystemReport
        {
            ReportType = normalizedType,
            TitleEn = titleEn,
            TitleAm = titleAm,
            DateFrom = dateFrom == default ? DateOnly.FromDateTime(DateTime.Today.AddDays(-7)) : dateFrom,
            DateTo = dateTo == default ? DateOnly.FromDateTime(DateTime.Today) : dateTo,
            Status = ReportStatus.Requested,
            RequestedBy = Actor,
            CreatedAt = DateTime.UtcNow
        };

        _db.SystemReports.Add(report);
        await _db.SaveChangesAsync();

        // Emit reportRequested -> queued to ReportGenerationWorker (async background) -> emits reportGenerated
        await _emitter.EmitReportRequestedAsync(new ReportEventArgs
        {
            EventName = "reportRequested",
            ReportId = report.Id,
            ReportType = report.ReportType,
            TitleEn = report.TitleEn,
            TitleAm = report.TitleAm,
            DateFrom = report.DateFrom,
            DateTo = report.DateTo,
            TriggeredBy = Actor,
            OccurredAt = DateTime.UtcNow
        });

        TempData["Success"] = _loc["ReportRequestedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> GenerateReport(int reportId)
    {
        var report = await _db.SystemReports.FindAsync(reportId);
        if (report == null)
        {
            TempData["Error"] = _loc["ReportNotFoundError"];
            return RedirectToAction(nameof(Index));
        }

        var result = await _reportGenerator.BuildAsync(report);
        report.ContentCsv = result.ContentCsv;
        report.SummaryText = result.SummaryText;
        report.Status = ReportStatus.Generated;
        report.GeneratedBy = Actor;
        report.GeneratedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        await _emitter.EmitReportGeneratedAsync(new ReportGeneratedNotificationArgs
        {
            Event = new ReportEventArgs
            {
                EventName = "reportGenerated",
                ReportId = report.Id,
                ReportType = report.ReportType,
                TitleEn = report.TitleEn,
                TitleAm = report.TitleAm,
                SummaryText = report.SummaryText,
                DateFrom = report.DateFrom,
                DateTo = report.DateTo,
                TriggeredBy = Actor,
                OccurredAt = DateTime.UtcNow
            },
            BuildResult = result
        });

        TempData["Success"] = _loc["ReportGeneratedSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> DownloadReport(int reportId)
    {
        var report = await _db.SystemReports.FindAsync(reportId);
        if (report == null || report.Status != ReportStatus.Generated || string.IsNullOrEmpty(report.ContentCsv))
        {
            TempData["Error"] = _loc["ReportNotReadyError"];
            return RedirectToAction(nameof(Index));
        }

        var preamble = Encoding.UTF8.GetPreamble();
        var body = Encoding.UTF8.GetBytes(report.ContentCsv);
        var bytes = preamble.Concat(body).ToArray();
        var fileName = $"{report.ReportType}_{report.Id}_{DateTime.UtcNow:yyyyMMdd}.csv";
        return File(bytes, "text/csv; charset=utf-8", fileName);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendBroadcastNotification(string titleEn, string titleAm, string messageEn, string messageAm, UserRole? targetRole)
    {
        if (string.IsNullOrWhiteSpace(titleEn) || string.IsNullOrWhiteSpace(messageEn))
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var record = new NotificationRecord
        {
            TitleEn = titleEn.Trim(),
            TitleAm = string.IsNullOrWhiteSpace(titleAm) ? titleEn.Trim() : titleAm.Trim(),
            MessageEn = messageEn.Trim(),
            MessageAm = string.IsNullOrWhiteSpace(messageAm) ? messageEn.Trim() : messageAm.Trim(),
            IsBroadcast = true,
            TargetRole = targetRole,
            Channel = "InApp+SignalR",
            SentBy = Actor,
            SentAt = DateTime.UtcNow
        };

        _db.Notifications.Add(record);
        _db.EventLogs.Add(new EventLog
        {
            EventType = "BroadcastNotificationSent",
            EntityName = nameof(NotificationRecord),
            DescriptionEn = $"Broadcast sent: {record.TitleEn} (Role={(targetRole?.ToString() ?? "All")}).",
            DescriptionAm = $"የጋራ ማሳወቂያ ተልኳል: {record.TitleAm}።",
            TriggeredBy = Actor
        });
        await _db.SaveChangesAsync();

        await _hub.Clients.All.SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "BroadcastNotification",
            messageEn = $"{record.TitleEn}: {record.MessageEn}",
            messageAm = $"{record.TitleAm}: {record.MessageAm}"
        });

        TempData["Success"] = _loc["NotificationSentSuccess"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendTargetedNotification(int targetUserId, string titleEn, string titleAm, string messageEn, string messageAm)
    {
        var target = await _db.AppUsers.FindAsync(targetUserId);
        if (target == null || string.IsNullOrWhiteSpace(titleEn) || string.IsNullOrWhiteSpace(messageEn))
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return RedirectToAction(nameof(Index));
        }

        var record = new NotificationRecord
        {
            TitleEn = titleEn.Trim(),
            TitleAm = string.IsNullOrWhiteSpace(titleAm) ? titleEn.Trim() : titleAm.Trim(),
            MessageEn = messageEn.Trim(),
            MessageAm = string.IsNullOrWhiteSpace(messageAm) ? messageEn.Trim() : messageAm.Trim(),
            IsBroadcast = false,
            TargetUserId = target.Id,
            TargetUserEmail = target.Email,
            TargetRole = target.Role,
            Channel = "Direct+SignalR",
            SentBy = Actor,
            SentAt = DateTime.UtcNow
        };

        _db.Notifications.Add(record);
        _db.EventLogs.Add(new EventLog
        {
            EventType = "TargetedNotificationSent",
            EntityName = nameof(NotificationRecord),
            DescriptionEn = $"Targeted notification sent to {target.Email}: {record.TitleEn}.",
            DescriptionAm = $"ለ{target.Email} የተለየ ማሳወቂያ ተልኳል: {record.TitleAm}።",
            TriggeredBy = Actor
        });
        await _db.SaveChangesAsync();

        await _hub.Clients.All.SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "TargetedNotification",
            messageEn = $"[{target.FullName}] {record.TitleEn}: {record.MessageEn}",
            messageAm = $"[{target.FullName}] {record.TitleAm}: {record.MessageAm}"
        });

        TempData["Success"] = _loc["NotificationSentSuccess"];
        return RedirectToAction(nameof(Index));
    }

    private async Task<SupportAdminViewModel> BuildViewModelAsync(string? search, string? roleFilter, string? doctorSearch)
    {
        var usersQuery = _db.AppUsers.AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLower();
            usersQuery = usersQuery.Where(u =>
                u.FullName.ToLower().Contains(s) ||
                u.Email.ToLower().Contains(s) ||
                u.PhoneNumber.ToLower().Contains(s));
        }

        if (!string.IsNullOrWhiteSpace(roleFilter) && Enum.TryParse<UserRole>(roleFilter, out var parsedRole))
        {
            usersQuery = usersQuery.Where(u => u.Role == parsedRole);
        }

        var doctorsQuery = _db.Doctors.Include(d => d.Department).AsQueryable();
        if (!string.IsNullOrWhiteSpace(doctorSearch))
        {
            var ds = doctorSearch.Trim().ToLower();
            doctorsQuery = doctorsQuery.Where(d =>
                d.FullNameEn.ToLower().Contains(ds) ||
                d.FullNameAm.ToLower().Contains(ds) ||
                d.SpecialtyEn.ToLower().Contains(ds) ||
                d.SpecialtyAm.ToLower().Contains(ds) ||
                d.RoomNumber.ToLower().Contains(ds));
        }

        return new SupportAdminViewModel
        {
            Users = await usersQuery.OrderByDescending(u => u.CreatedAt).ToListAsync(),
            Reports = await _db.SystemReports.OrderByDescending(r => r.CreatedAt).Take(30).ToListAsync(),
            Notifications = await _db.Notifications.OrderByDescending(n => n.SentAt).Take(50).ToListAsync(),
            Doctors = await doctorsQuery.OrderBy(d => d.FullNameEn).ToListAsync(),
            ContactMessages = await _db.ContactMessages.OrderByDescending(c => c.SubmittedAt).Take(30).ToListAsync(),
            UserSearch = search,
            RoleFilter = roleFilter,
            DoctorSearch = doctorSearch
        };
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkContactMessageRead(int id)
    {
        var msg = await _db.ContactMessages.FindAsync(id);
        if (msg != null)
        {
            msg.IsRead = true;
            await _db.SaveChangesAsync();
        }
        return RedirectToAction(nameof(Index));
    }
}
