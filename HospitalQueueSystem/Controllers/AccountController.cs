using System.Security.Claims;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;

namespace HospitalQueueSystem.Controllers;

public class AccountController : Controller
{
    private readonly AuthService _auth;
    private readonly LocalizationService _loc;

    public AccountController(AuthService auth, LocalizationService loc)
    {
        _auth = auth;
        _loc = loc;
    }

    [HttpGet]
    public IActionResult Login(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            var roleStr = User.FindFirstValue(ClaimTypes.Role);
            if (Enum.TryParse<UserRole>(roleStr, out var role))
            {
                int.TryParse(User.FindFirstValue("DoctorId"), out var docId);
                return Redirect(AuthService.GetDashboardUrlForRole(role, docId > 0 ? docId : null));
            }
        }

        return View(new LoginInput { ReturnUrl = returnUrl });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(LoginInput input)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = _loc["InvalidCredentials"];
            return View(input);
        }

        var (success, errorKey, user) = await _auth.AuthenticateAsync(input.Email, input.Password);
        if (!success || user == null)
        {
            TempData["Error"] = errorKey switch
            {
                "AccountLockedError" => _loc.IsAmharic
                    ? "መለያው ከተደጋጋሚ የተሳሳተ ሙከራ በኋላ ለ15 ደቂቃ ታግዷል።"
                    : "Account temporarily locked for 15 minutes due to repeated failed login attempts.",
                _ => _loc[errorKey]
            };
            return View(input);
        }

        var principal = _auth.CreatePrincipal(user);
        await HttpContext.SignInAsync("HospitalCookieAuth", principal, new AuthenticationProperties
        {
            IsPersistent = input.RememberMe,
            ExpiresUtc = DateTimeOffset.UtcNow.AddHours(8)
        });

        if (!Request.Cookies.ContainsKey(CookieRequestCultureProvider.DefaultCookieName) &&
            !string.IsNullOrEmpty(user.PreferredLanguage))
        {
            Response.Cookies.Append(
                CookieRequestCultureProvider.DefaultCookieName,
                CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(user.PreferredLanguage == "am" ? "am" : "en")),
                new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1), IsEssential = true, SameSite = SameSiteMode.Lax }
            );
        }

        if (!string.IsNullOrEmpty(input.ReturnUrl) && Url.IsLocalUrl(input.ReturnUrl))
            return LocalRedirect(input.ReturnUrl);

        return Redirect(AuthService.GetDashboardUrlForRole(user.Role, user.DoctorId));
    }

    [HttpGet]
    public IActionResult Register()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            var roleStr = User.FindFirstValue(ClaimTypes.Role);
            if (Enum.TryParse<UserRole>(roleStr, out var role))
            {
                int.TryParse(User.FindFirstValue("DoctorId"), out var docId);
                return Redirect(AuthService.GetDashboardUrlForRole(role, docId > 0 ? docId : null));
            }
            return RedirectToAction("Index", "Home");
        }

        return View(new RegisterInput { PreferredLanguage = _loc.CurrentLang });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Register(RegisterInput input)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = _loc["RegistrationValidationError"];
            return View(input);
        }

        var (success, errorKey, user) = await _auth.RegisterPatientAsync(input);
        if (!success || user == null)
        {
            TempData["Error"] = errorKey switch
            {
                "InvalidPhoneError" => _loc.IsAmharic
                    ? "እባክዎ ትክክለኛ የኢትዮጵያ ስልክ ቁጥር ያስገቡ (09...፣ 07... ወይም +251...)።"
                    : "Please enter a valid Ethiopian phone number (09..., 07..., or +251...).",
                "WeakPasswordError" => _loc.IsAmharic
                    ? "የይለፍ ቃሉ ቢያንስ 8 ፊደላት፣ አንድ ትልቅ ፊደል፣ አንድ ትንሽ ፊደል እና አንድ ቁጥር መያዝ አለበት።"
                    : "Password must be at least 8 characters and include uppercase, lowercase, and a number.",
                _ => _loc[errorKey]
            };
            return View(input);
        }

        TempData["Success"] = _loc["RegistrationSuccess"];
        return RedirectToAction(nameof(Login));
    }

    [Authorize]
    [HttpGet]
    public IActionResult ChangePassword() => View(new ChangePasswordInput());

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangePassword(ChangePasswordInput input)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return View(input);
        }

        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return RedirectToAction(nameof(Login));

        var (ok, errorKey) = await _auth.ChangePasswordAsync(userId, input.CurrentPassword, input.NewPassword);
        if (!ok)
        {
            TempData["Error"] = errorKey == "WeakPasswordError"
                ? (_loc.IsAmharic
                    ? "የይለፍ ቃሉ ቢያንስ 8 ፊደላት፣ ትልቅ/ትንሽ ፊደል እና ቁጥር መያዝ አለበት።"
                    : "Password must be at least 8 characters with uppercase, lowercase, and a number.")
                : _loc[errorKey];
            return View(input);
        }

        TempData["Success"] = _loc.IsAmharic ? "የይለፍ ቃልዎ በተሳካ ሁኔታ ተቀይሯል።" : "Password changed successfully.";
        var roleStr = User.FindFirstValue(ClaimTypes.Role);
        if (Enum.TryParse<UserRole>(roleStr, out var role))
        {
            int.TryParse(User.FindFirstValue("DoctorId"), out var docId);
            return Redirect(AuthService.GetDashboardUrlForRole(role, docId > 0 ? docId : null));
        }
        return RedirectToAction("Index", "Home");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync("HospitalCookieAuth");
        TempData["Success"] = _loc["LoggedOutSuccess"];
        return RedirectToAction("Login", "Account");
    }

    [HttpGet]
    public IActionResult AccessDenied() => View();
}
