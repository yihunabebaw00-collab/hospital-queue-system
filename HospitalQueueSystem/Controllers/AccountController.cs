using System.Security.Claims;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.Authentication;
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
            TempData["Error"] = _loc[errorKey];
            return View(input);
        }

        var principal = _auth.CreatePrincipal(user);
        await HttpContext.SignInAsync("HospitalCookieAuth", principal, new AuthenticationProperties
        {
            IsPersistent = input.RememberMe,
            ExpiresUtc = DateTimeOffset.UtcNow.AddHours(8)
        });

        // Set preferred language cookie only if user hasn't already chosen one in this browser
        if (!Request.Cookies.ContainsKey(CookieRequestCultureProvider.DefaultCookieName) &&
            !string.IsNullOrEmpty(user.PreferredLanguage))
        {
            Response.Cookies.Append(
                CookieRequestCultureProvider.DefaultCookieName,
                CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(user.PreferredLanguage == "am" ? "am" : "en")),
                new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1), IsEssential = true }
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
            TempData["Error"] = _loc[errorKey];
            return View(input);
        }

        // After a successful registration, send the user to the Login page (no auto sign-in)
        TempData["Success"] = _loc["RegistrationSuccess"];
        return RedirectToAction(nameof(Login));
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
    public IActionResult AccessDenied()
    {
        return View();
    }
}
