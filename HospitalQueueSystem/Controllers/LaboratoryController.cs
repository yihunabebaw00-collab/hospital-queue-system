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
    private readonly IHubContext<QueueHub> _hub;

    public LaboratoryController(ApplicationDbContext db, LabService lab, LocalizationService loc, IHubContext<QueueHub> hub)
    {
        _db = db;
        _lab = lab;
        _loc = loc;
        _hub = hub;
    }

    public async Task<IActionResult> Index()
    {
        var orders = await _db.LabOrders
            .Include(o => o.Patient)
            .Include(o => o.Doctor)
            .Where(o => o.Status == LabOrderStatus.Pending || o.Status == LabOrderStatus.Completed)
            .OrderBy(o => o.Status)
            .ThenByDescending(o => o.CreatedAt)
            .Take(60)
            .ToListAsync();
        return View(orders);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SubmitResult(int orderId, string result)
    {
        var ok = await _lab.SubmitResultAsync(orderId, result, User.FindFirstValue(ClaimTypes.Email) ?? "Lab");
        TempData[ok ? "Success" : "Error"] = _loc[ok ? "LabResultSavedSuccess" : "InvalidInputError"];
        if (ok)
            await _hub.Clients.All.SendAsync("ReceiveQueueUpdate", new { eventType = "labResult", occurredAt = DateTime.UtcNow });
        return RedirectToAction(nameof(Index));
    }
}
