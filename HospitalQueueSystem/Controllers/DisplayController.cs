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

    public async Task<IActionResult> Index(string? dept = null)
    {
        var vm = await BuildBoardModelAsync(dept);
        return View(vm);
    }

    [HttpGet]
    public async Task<IActionResult> BoardData(string? dept = null)
    {
        var isAm = _loc.IsAmharic;
        var vm = await BuildBoardModelAsync(dept);

        return Json(new
        {
            localTime = HospitalClock.LocalNow.ToString("HH:mm:ss"),
            ethiopianDate = HospitalClock.FormatEthiopianNow(isAm),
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
                priorityKey = t.Priority.ToString(),
                waitMinutes = Math.Max(0, (int)(DateTime.UtcNow - t.JoinedAt).TotalMinutes)
            })
        });
    }

    private async Task<DisplayBoardViewModel> BuildBoardModelAsync(string? dept)
    {
        var today = HospitalClock.Today;
        var normDept = string.IsNullOrWhiteSpace(dept) ? null : dept.Trim().ToUpperInvariant();

        var servingQuery = _db.QueueTickets
            .Include(q => q.Doctor)
            .Include(q => q.Department)
            .Where(q => q.VisitDate == today && (q.Status == QueueStatus.Called || q.Status == QueueStatus.InConsultation));

        var upNextQuery = _db.QueueTickets
            .Include(q => q.Department)
            .Where(q => q.VisitDate == today && q.Status == QueueStatus.Waiting);

        if (normDept != null)
        {
            servingQuery = servingQuery.Where(q => q.Department != null && q.Department.Code.ToUpper() == normDept);
            upNextQuery = upNextQuery.Where(q => q.Department != null && q.Department.Code.ToUpper() == normDept);
        }

        return new DisplayBoardViewModel
        {
            SelectedDepartmentCode = normDept,
            NowServing = await servingQuery.OrderByDescending(q => q.CalledAt).Take(6).ToListAsync(),
            UpNext = await upNextQuery.OrderByDescending(q => q.Priority).ThenBy(q => q.JoinedAt).Take(10).ToListAsync(),
            Departments = await _db.Departments.OrderBy(d => d.NameEn).ToListAsync()
        };
    }
}
