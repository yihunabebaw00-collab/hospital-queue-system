using System.Security.Claims;
using HospitalQueueSystem.Data;
using HospitalQueueSystem.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Services;

public class AuthService
{
    private const int MaxFailedAttempts = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    private readonly ApplicationDbContext _db;
    private readonly CodeGenerator _codes;
    private readonly PasswordHasher<AppUser> _hasher = new();

    public AuthService(ApplicationDbContext db, CodeGenerator codes)
    {
        _db = db;
        _codes = codes;
    }

    public static bool IsStrongPassword(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < 8)
            return false;
        var hasUpper = password.Any(char.IsUpper);
        var hasLower = password.Any(char.IsLower);
        var hasDigit = password.Any(char.IsDigit);
        return hasUpper && hasLower && hasDigit;
    }

    public async Task<(bool Success, string ErrorKey, AppUser? User)> AuthenticateAsync(string email, string password)
    {
        var normalized = email.Trim().ToLowerInvariant();
        var user = await _db.AppUsers.FirstOrDefaultAsync(u => u.Email.ToLower() == normalized);

        if (user == null)
            return (false, "InvalidCredentials", null);

        if (user.LockoutEndUtc.HasValue && user.LockoutEndUtc.Value > DateTime.UtcNow)
            return (false, "AccountLockedError", null);

        if (user.IsBlocked)
            return (false, "UserBlockedError", null);

        if (!user.IsActive)
            return (false, "UserInactiveError", null);

        var verify = _hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (verify == PasswordVerificationResult.Failed)
        {
            user.FailedLoginAttempts++;
            if (user.FailedLoginAttempts >= MaxFailedAttempts)
            {
                user.LockoutEndUtc = DateTime.UtcNow.Add(LockoutDuration);
                user.FailedLoginAttempts = 0;
                _db.EventLogs.Add(new EventLog
                {
                    EventType = "AccountLockedOut",
                    EntityName = nameof(AppUser),
                    EntityId = user.Id,
                    DescriptionEn = $"Account {user.Email} locked for 15 minutes after repeated failed logins.",
                    DescriptionAm = $"መለያ {user.Email} ከተደጋጋሚ የተሳሳተ ሙከራ በኋላ ለ15 ደቂቃ ታግዷል።",
                    TriggeredBy = user.Email
                });
            }
            await _db.SaveChangesAsync();
            return (false, "InvalidCredentials", null);
        }

        var settings = await _db.SystemSettings.FirstOrDefaultAsync();
        if (settings?.MaintenanceMode == true && user.Role != UserRole.SuperAdmin)
            return (false, "MaintenanceActiveError", null);

        user.FailedLoginAttempts = 0;
        user.LockoutEndUtc = null;
        user.LastLoginAt = DateTime.UtcNow;

        _db.EventLogs.Add(new EventLog
        {
            EventType = "UserLoggedIn",
            EntityName = nameof(AppUser),
            EntityId = user.Id,
            DescriptionEn = $"{user.FullName} ({user.Role}) logged in.",
            DescriptionAm = $"{user.FullName} ({user.Role}) ወደ ስርዓቱ ገብተዋል።",
            TriggeredBy = user.Email
        });
        await _db.SaveChangesAsync();

        return (true, string.Empty, user);
    }

    public async Task<(bool Success, string ErrorKey, AppUser? User)> RegisterPatientAsync(RegisterInput input)
    {
        var normalized = input.Email.Trim().ToLowerInvariant();
        if (await _db.AppUsers.AnyAsync(u => u.Email.ToLower() == normalized))
            return (false, "EmailAlreadyExists", null);

        if (!HospitalClock.IsValidEthiopianPhone(input.PhoneNumber))
            return (false, "InvalidPhoneError", null);

        if (!IsStrongPassword(input.Password))
            return (false, "WeakPasswordError", null);

        var phone = HospitalClock.NormalizePhone(input.PhoneNumber);
        var fullName = input.FullName.Trim();

        // Match ONLY when both Phone AND FullName match (prevents overwriting a family member's medical identity!)
        var patient = await _db.Patients.FirstOrDefaultAsync(p =>
            p.PhoneNumber == phone && p.FullName.ToLower() == fullName.ToLower());

        if (patient == null)
        {
            patient = new Patient
            {
                MedicalRecordNumber = await _codes.NextMrnAsync(),
                FullName = fullName,
                PhoneNumber = phone,
                Email = normalized,
                PreferredLanguage = input.PreferredLanguage == "am" ? "am" : "en"
            };
            _db.Patients.Add(patient);
            await _db.SaveChangesAsync();
        }
        else if (string.IsNullOrWhiteSpace(patient.Email))
        {
            patient.Email = normalized;
        }

        var user = new AppUser
        {
            FullName = fullName,
            Email = normalized,
            PhoneNumber = phone,
            Role = UserRole.Patient,
            PreferredLanguage = input.PreferredLanguage == "am" ? "am" : "en",
            PatientId = patient.Id,
            IsActive = true
        };
        user.PasswordHash = _hasher.HashPassword(user, input.Password);

        _db.AppUsers.Add(user);
        _db.EventLogs.Add(new EventLog
        {
            EventType = "PatientRegistered",
            EntityName = nameof(AppUser),
            DescriptionEn = $"New patient account registered: {user.FullName} ({user.Email}).",
            DescriptionAm = $"አዲስ የታካሚ መለያ ተመዝግቧል: {user.FullName} ({user.Email})።",
            TriggeredBy = user.Email
        });
        await _db.SaveChangesAsync();

        return (true, string.Empty, user);
    }

    public async Task<(bool Success, string ErrorKey)> ChangePasswordAsync(int userId, string currentPassword, string newPassword)
    {
        var user = await _db.AppUsers.FindAsync(userId);
        if (user == null)
            return (false, "UserNotFoundError");

        var verify = _hasher.VerifyHashedPassword(user, user.PasswordHash, currentPassword);
        if (verify == PasswordVerificationResult.Failed)
            return (false, "InvalidCredentials");

        if (!IsStrongPassword(newPassword))
            return (false, "WeakPasswordError");

        user.PasswordHash = _hasher.HashPassword(user, newPassword);
        _db.EventLogs.Add(new EventLog
        {
            EventType = "PasswordChanged",
            EntityName = nameof(AppUser),
            EntityId = user.Id,
            DescriptionEn = $"{user.Email} changed their password.",
            DescriptionAm = $"{user.Email} የይለፍ ቃላቸውን ቀይረዋል።",
            TriggeredBy = user.Email
        });
        await _db.SaveChangesAsync();
        return (true, string.Empty);
    }

    public ClaimsPrincipal CreatePrincipal(AppUser user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.FullName),
            new(ClaimTypes.Email, user.Email),
            new(ClaimTypes.Role, user.Role.ToString()),
            new("PreferredLanguage", user.PreferredLanguage)
        };

        if (user.DoctorId.HasValue)
            claims.Add(new("DoctorId", user.DoctorId.Value.ToString()));

        if (user.PatientId.HasValue)
            claims.Add(new("PatientId", user.PatientId.Value.ToString()));

        if (!string.IsNullOrWhiteSpace(user.PhoneNumber))
            claims.Add(new("PhoneNumber", user.PhoneNumber));

        var identity = new ClaimsIdentity(claims, "HospitalCookieAuth");
        return new ClaimsPrincipal(identity);
    }

    public static string GetDashboardUrlForRole(UserRole role, int? doctorId = null) => role switch
    {
        UserRole.SuperAdmin => "/SuperAdmin/Index",
        UserRole.OperationsAdmin => "/OperationsAdmin/Index",
        UserRole.SupportAdmin => "/SupportAdmin/Index",
        UserRole.FinanceOfficer => "/Finance/Index",
        UserRole.Pharmacist => "/Pharmacy/Index",
        UserRole.LabTechnician => "/Laboratory/Index",
        UserRole.Doctor => doctorId.HasValue ? $"/Doctor/Index?doctorId={doctorId.Value}" : "/Doctor/Index",
        UserRole.Receptionist => "/Receptionist/Index",
        UserRole.Patient => "/Patient/Index",
        _ => "/Home/Index"
    };

    public string HashPassword(AppUser user, string password) => _hasher.HashPassword(user, password);
}
