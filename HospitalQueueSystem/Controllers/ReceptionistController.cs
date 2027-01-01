using HospitalQueueSystem.Data;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Controllers;

[Authorize(Roles = "Receptionist")]
public class ReceptionistController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly AppointmentService _appointmentService;
    private readonly QueueService _queueService;
    private readonly LocalizationService _loc;

    public ReceptionistController(
        ApplicationDbContext db,
        AppointmentService appointmentService,
        QueueService queueService,
        LocalizationService loc)
    {
        _db = db;
        _appointmentService = appointmentService;
        _queueService = queueService;
        _loc = loc;
    }

    public async Task<IActionResult> Index()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);

        var vm = new ReceptionistViewModel
        {
            Departments = await _db.Departments.OrderBy(d => d.NameEn).ToListAsync(),
            Doctors = await _db.Doctors.Include(d => d.Department).Where(d => d.IsAvailable).ToListAsync(),
            PendingCheckIns = await _db.Appointments
                .Include(a => a.Patient)
                .Include(a => a.Doctor)
                .Include(a => a.Department)
                .Where(a => a.AppointmentDate == today && a.Status == AppointmentStatus.Booked)
                .OrderBy(a => a.TimeSlot)
                .ToListAsync(),
            ActiveQueue = await _db.QueueTickets
                .Include(q => q.Patient)
                .Include(q => q.Doctor)
                .Include(q => q.Department)
                .Where(q => q.Status == QueueStatus.Waiting || q.Status == QueueStatus.Called || q.Status == QueueStatus.InConsultation || q.Status == QueueStatus.AwaitingPayment || q.Status == QueueStatus.AtLaboratory)
                .OrderByDescending(q => q.Priority)
                .ThenBy(q => q.JoinedAt)
                .ToListAsync()
        };

        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CheckIn(int appointmentId, PriorityLevel priority = PriorityLevel.Normal)
    {
        var (ok, ticket) = await _appointmentService.CheckInAppointmentAsync(appointmentId, priority);
        TempData[ok ? "Success" : "Error"] = ok && ticket != null
            ? $"{_loc["CheckInSuccess"]} ({ticket.TicketNumber})"
            : "Check-in failed.";

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WalkIn([Bind(Prefix = "WalkIn")] WalkInInput input)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = "Please fill all walk-in fields.";
            return RedirectToAction(nameof(Index));
        }

        var ticket = await _queueService.IssueWalkInTicketAsync(input, _loc.CurrentLang);
        TempData[ticket != null ? "Success" : "Error"] = ticket != null
            ? $"{_loc["WalkInSuccess"]} ({ticket.TicketNumber})"
            : "Failed to issue walk-in ticket.";

        return RedirectToAction(nameof(Index));
    }
}
