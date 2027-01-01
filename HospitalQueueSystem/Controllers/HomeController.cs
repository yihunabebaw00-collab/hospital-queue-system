using HospitalQueueSystem.Data;
using HospitalQueueSystem.Hubs;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Controllers;

public class HomeController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly IHubContext<QueueHub> _hub;
    private readonly LocalizationService _loc;

    public HomeController(ApplicationDbContext db, IHubContext<QueueHub> hub, LocalizationService loc)
    {
        _db = db;
        _hub = hub;
        _loc = loc;
    }

    public async Task<IActionResult> Index()
    {
        var vm = new HomeViewModel
        {
            Slides = await _db.HomeSlides.OrderBy(s => s.SortOrder).ThenBy(s => s.Id).ToListAsync(),
            Departments = await _db.Departments.Include(d => d.Doctors.Where(doc => doc.IsActive)).OrderBy(d => d.NameEn).ToListAsync(),
            Settings = await _db.SystemSettings.FirstOrDefaultAsync() ?? new SystemSetting()
        };

        return View(vm);
    }

    public IActionResult About() => View();

    public IActionResult Faq() => View();

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error() => View();

    public async Task<IActionResult> Services()
    {
        var today = HospitalClock.Today;
        var vm = new ServicesViewModel
        {
            Departments = await _db.Departments.Include(d => d.Doctors.Where(doc => doc.IsActive)).OrderBy(d => d.NameEn).ToListAsync(),
            Doctors = await _db.Doctors.Include(d => d.Department).Where(d => d.IsActive).OrderBy(d => d.FullNameEn).ToListAsync(),
            Schedules = await _db.DoctorSchedules.Include(s => s.Doctor).Where(s => s.IsWorkingDay).OrderBy(s => s.DoctorId).ThenBy(s => s.DayOfWeek).ToListAsync(),
            UpcomingHolidays = await _db.Holidays.Where(h => h.HolidayDate >= today).OrderBy(h => h.HolidayDate).Take(10).ToListAsync(),
            AvailableMedications = await _db.Medications.Where(m => m.IsActive && m.StockQuantity > 0).OrderBy(m => m.NameEn).ToListAsync(),
            Settings = await _db.SystemSettings.FirstOrDefaultAsync() ?? new SystemSetting()
        };

        return View(vm);
    }

    public async Task<IActionResult> Departments(string? dept)
    {
        var vm = new DepartmentsViewModel
        {
            Departments = await _db.Departments.Include(d => d.Doctors.Where(doc => doc.IsActive)).OrderBy(d => d.NameEn).ToListAsync(),
            Doctors = await _db.Doctors.Include(d => d.Department).Where(d => d.IsActive).OrderBy(d => d.FullNameEn).ToListAsync(),
            SelectedSlug = string.IsNullOrWhiteSpace(dept) ? "opd" : dept.Trim().ToLowerInvariant()
        };

        return View(vm);
    }

    [HttpGet]
    public IActionResult Contact() => View(new ContactInput());

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Contact(ContactInput input)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = _loc["InvalidInputError"];
            return View(input);
        }

        // Basic anti-spam duplicate check (same email within last 2 minutes)
        var cutoff = DateTime.UtcNow.AddMinutes(-2);
        var emailNorm = input.Email.Trim().ToLowerInvariant();
        if (await _db.ContactMessages.AnyAsync(c => c.Email.ToLower() == emailNorm && c.SubmittedAt >= cutoff))
        {
            TempData["Error"] = _loc.IsAmharic
                ? "እባክዎ ሌላ መልእክት ከመላክዎ በፊት ጥቂት ደቂቃ ይጠብቁ።"
                : "Please wait a couple of minutes before submitting another message.";
            return View(input);
        }

        var msg = new ContactMessage
        {
            FirstName = input.FirstName.Trim(),
            LastName = input.LastName.Trim(),
            Phone = input.Phone.Trim(),
            Email = emailNorm,
            Message = input.Message.Trim(),
            SubmittedAt = DateTime.UtcNow
        };

        _db.ContactMessages.Add(msg);
        _db.Notifications.Add(new NotificationRecord
        {
            TitleEn = $"New Contact Message from {msg.FirstName} {msg.LastName}",
            TitleAm = $"አዲስ የእውቂያ መልእክት ከ {msg.FirstName} {msg.LastName}",
            MessageEn = $"Phone: {msg.Phone} | Email: {msg.Email} | {msg.Message}",
            MessageAm = $"ስልክ: {msg.Phone} | ኢሜይል: {msg.Email} | {msg.Message}",
            IsBroadcast = false,
            TargetRole = UserRole.SupportAdmin,
            Channel = "ContactForm",
            SentBy = msg.Email,
            SentAt = DateTime.UtcNow
        });
        _db.EventLogs.Add(new EventLog
        {
            EventType = "contactMessageReceived",
            EntityName = nameof(ContactMessage),
            DescriptionEn = $"Contact message received from {msg.FirstName} {msg.LastName} ({msg.Email}).",
            DescriptionAm = $"ከ{msg.FirstName} {msg.LastName} ({msg.Email}) የእውቂያ መልእክት ደርሷል።",
            TriggeredBy = msg.Email
        });
        await _db.SaveChangesAsync();

        // Scope strictly to SupportAdmin (never broadcast contact inquiries to public clients!)
        await _hub.Clients.Groups("role-SupportAdmin", "role-SuperAdmin").SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "contactMessageReceived",
            messageEn = $"New contact inquiry from {msg.FirstName} {msg.LastName}",
            messageAm = $"አዲስ የእውቂያ መልእክት ከ {msg.FirstName} {msg.LastName}"
        });

        TempData["Success"] = _loc["ContactMessageSentSuccess"];
        return RedirectToAction(nameof(Contact));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult SetLanguage(string culture, string? returnUrl)
    {
        var safeCulture = culture == "am" ? "am" : "en";
        Response.Cookies.Append(
            CookieRequestCultureProvider.DefaultCookieName,
            CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(safeCulture)),
            new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1), IsEssential = true, SameSite = SameSiteMode.Lax }
        );

        if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);

        return RedirectToAction(nameof(Index));
    }
}
