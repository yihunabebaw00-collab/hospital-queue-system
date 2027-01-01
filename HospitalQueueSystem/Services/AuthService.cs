using System.Security.Claims;
using HospitalQueueSystem.Data;
using HospitalQueueSystem.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Services;

public class AuthService
{
    private readonly ApplicationDbContext _db;
    private readonly PasswordHasher<AppUser> _hasher = new();

    public AuthService(ApplicationDbContext db)
    {
        _db = db;
    }

    public async Task<(bool Success, string ErrorKey, AppUser? User)> AuthenticateAsync(string email, string password)
    {
        var normalized = email.Trim().ToLowerInvariant();
        var user = await _db.AppUsers.FirstOrDefaultAsync(u => u.Email.ToLower() == normalized);

        if (user == null)
            return (false, "InvalidCredentials", null);

        if (user.IsBlocked)
            return (false, "UserBlockedError", null);

        if (!user.IsActive)
            return (false, "UserInactiveError", null);

        var verify = _hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (verify == PasswordVerificationResult.Failed)
            return (false, "InvalidCredentials", null);

        var settings = await _db.SystemSettings.FirstOrDefaultAsync();
        if (settings?.MaintenanceMode == true && user.Role != UserRole.SuperAdmin)
            return (false, "MaintenanceActiveError", null);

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

        var phone = input.PhoneNumber.Trim();
        var patient = await _db.Patients.FirstOrDefaultAsync(p => p.PhoneNumber == phone);
        if (patient == null)
        {
            var mrnCount = await _db.Patients.CountAsync() + 1001;
            patient = new Patient
            {
                MedicalRecordNumber = $"MRN-{mrnCount}-{Random.Shared.Next(10, 99)}",
                FullName = input.FullName.Trim(),
                PhoneNumber = phone,
                Email = normalized,
                PreferredLanguage = input.PreferredLanguage == "am" ? "am" : "en"
            };
            _db.Patients.Add(patient);
            await _db.SaveChangesAsync();
        }

        var user = new AppUser
        {
            FullName = input.FullName.Trim(),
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
