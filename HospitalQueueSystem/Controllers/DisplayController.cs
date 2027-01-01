using HospitalQueueSystem.Data;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Controllers;

public class DisplayController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly LocalizationService _loc;

    public DisplayController(ApplicationDbContext db, LocalizationService loc)
    {
        _db = db;
        _loc = loc;
    }

    public async Task<IActionResult> Index()
    {
        var vm = await BuildBoardModelAsync();
        return View(vm);
    }

    [HttpGet]
    public async Task<IActionResult> BoardData()
    {
        var isAm = _loc.IsAmharic;
        var vm = await BuildBoardModelAsync();

        return Json(new
        {
            nowServing = vm.NowServing.Select(t => new
            {
                ticketNumber = t.TicketNumber,
                roomNumber = t.RoomNumber,
                doctorName = t.Doctor?.GetName(isAm) ?? "",
                departmentName = t.Department?.GetName(isAm) ?? "",
                status = _loc.QueueStatusText(t.Status),
                priority = t.Priority.ToString()
            }),
            upNext = vm.UpNext.Select(t => new
            {
                ticketNumber = t.TicketNumber,
                roomNumber = t.RoomNumber,
                departmentName = t.Department?.GetName(isAm) ?? "",
                priority = _loc.PriorityText(t.Priority),
                priorityKey = t.Priority.ToString()
            })
        });
    }

    private async Task<DisplayBoardViewModel> BuildBoardModelAsync()
    {
        return new DisplayBoardViewModel
        {
            NowServing = await _db.QueueTickets
                .Include(q => q.Doctor)
                .Include(q => q.Department)
                .Where(q => q.Status == QueueStatus.Called || q.Status == QueueStatus.InConsultation)
                .OrderByDescending(q => q.CalledAt)
                .Take(6)
                .ToListAsync(),
            UpNext = await _db.QueueTickets
                .Include(q => q.Department)
                .Where(q => q.Status == QueueStatus.Waiting)
                .OrderByDescending(q => q.Priority)
                .ThenBy(q => q.JoinedAt)
                .Take(8)
                .ToListAsync(),
            Departments = await _db.Departments.OrderBy(d => d.NameEn).ToListAsync()
        };
    }
}
