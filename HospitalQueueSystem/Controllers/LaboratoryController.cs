using System.Security.Claims;
using HospitalQueueSystem.Data;
using HospitalQueueSystem.Hubs;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Controllers;

[Authorize(Roles = "LabTechnician")]
public class LaboratoryController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly LabService _lab;
    private readonly LocalizationService _loc;
    private readonly PermissionService _permissions;
    private readonly IHubContext<QueueHub> _hub;
    private readonly IWebHostEnvironment _env;

    public LaboratoryController(
        ApplicationDbContext db,
        LabService lab,
        LocalizationService loc,
        PermissionService permissions,
        IHubContext<QueueHub> hub,
        IWebHostEnvironment env)
    {
        _db = db;
        _lab = lab;
        _loc = loc;
        _permissions = permissions;
        _hub = hub;
        _env = env;
    }

    private string Actor => User.FindFirstValue(ClaimTypes.Email) ?? "Lab";

    public async Task<IActionResult> Index(string? search = null)
    {
        if (!await _permissions.IsGrantedAsync(UserRole.LabTechnician, "ProcessLabOrders"))
            return RedirectToAction("AccessDenied", "Account");

        var query = _db.LabOrders
            .Include(o => o.Patient)
            .Include(o => o.Doctor)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLower();
            query = query.Where(o =>
                o.OrderCode.ToLower().Contains(s) ||
                o.TestName.ToLower().Contains(s) ||
                (o.Patient != null && o.Patient.FullName.ToLower().Contains(s)));
        }

        // Show AwaitingPayment too so lab technicians have full visibility of incoming tests
        var orders = await query
            .OrderBy(o => o.Status == LabOrderStatus.Pending ? 0 : o.Status == LabOrderStatus.AwaitingPayment ? 1 : 2)
            .ThenByDescending(o => o.CreatedAt)
            .Take(80)
            .ToListAsync();

        ViewBag.Search = search;
        return View(orders);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SubmitResult(
        int orderId, string result, string? referenceRange = null, bool isAbnormal = false, IFormFile? attachment = null)
    {
        if (!await _permissions.IsGrantedAsync(UserRole.LabTechnician, "ProcessLabOrders"))
            return RedirectToAction("AccessDenied", "Account");

        string? attachmentPath = null;
        if (attachment != null && attachment.Length > 0)
        {
            if (!await FileValidationHelper.IsValidLabAttachmentAsync(attachment))
            {
                TempData["Error"] = _loc.IsAmharic
                    ? "የተፈቀዱ የማያያዣ ፋይሎች PDF, PNG, JPG, WEBP ብቻ ናቸው።"
                    : "Only PDF, PNG, JPG, and WEBP lab attachments are allowed.";
                return RedirectToAction(nameof(Index));
            }

            var dir = Path.Combine(_env.WebRootPath, "uploads", "lab");
            Directory.CreateDirectory(dir);
            var ext = Path.GetExtension(attachment.FileName).ToLowerInvariant();
            var name = $"lab_{orderId}_{DateTime.UtcNow:yyyyMMddHHmmss}_{Guid.NewGuid():N}{ext}";
            await using var fs = new FileStream(Path.Combine(dir, name), FileMode.Create);
            await attachment.CopyToAsync(fs);
            attachmentPath = $"/uploads/lab/{name}";
        }

        var ok = await _lab.SubmitResultAsync(orderId, result, Actor, referenceRange, isAbnormal, attachmentPath);
        TempData[ok ? "Success" : "Error"] = _loc[ok ? "LabResultSavedSuccess" : "InvalidInputError"];
        if (ok)
        {
            await _hub.Clients.Groups("role-Doctor", "role-LabTechnician").SendAsync("ReceiveQueueUpdate", new
            {
                eventType = "labResult",
                occurredAt = DateTime.UtcNow
            });
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RejectSpecimen(int orderId, string reason)
    {
        if (!await _permissions.IsGrantedAsync(UserRole.LabTechnician, "ProcessLabOrders"))
            return RedirectToAction("AccessDenied", "Account");

        var ok = await _lab.RejectSpecimenAsync(orderId, reason, Actor);
        TempData[ok ? "Success" : "Error"] = ok
            ? (_loc.IsAmharic ? "ናሙናው ውድቅ ተደርጎ ለዶክተሩ ተልኳል።" : "Specimen rejected and doctor notified.")
            : _loc["InvalidInputError"];
        if (ok)
        {
            await _hub.Clients.Groups("role-Doctor", "role-LabTechnician").SendAsync("ReceiveQueueUpdate", new
            {
                eventType = "labSpecimenRejected",
                occurredAt = DateTime.UtcNow
            });
        }
        return RedirectToAction(nameof(Index));
    }
}
