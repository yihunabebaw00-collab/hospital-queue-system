using HospitalQueueSystem.Data;
using HospitalQueueSystem.Events;
using HospitalQueueSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Services;

public class AppointmentService
{
    private readonly ApplicationDbContext _db;
    private readonly SlotLockService _slotLock;
    private readonly CodeGenerator _codes;

    public event AsyncEventHandler<AppointmentBookedEventArgs>? AppointmentBooked;
    public event AsyncEventHandler<AppointmentCancelledEventArgs>? AppointmentCancelled;
    public event AsyncEventHandler<PatientCheckedInEventArgs>? PatientCheckedIn;

    public AppointmentService(
        ApplicationDbContext db,
        SlotLockService slotLock,
        CodeGenerator codes,
        NotificationEventHandler notificationHandler)
    {
        _db = db;
        _slotLock = slotLock;
        _codes = codes;

        AppointmentBooked += notificationHandler.OnAppointmentBookedAsync;
        AppointmentCancelled += notificationHandler.OnAppointmentCancelledAsync;
        PatientCheckedIn += notificationHandler.OnPatientCheckedInAsync;
    }

    public static readonly string[] DefaultTimeSlots =
    {
        "08:30", "09:00", "09:30", "10:00", "10:30",
        "11:00", "11:30", "14:00", "14:30", "15:00", "15:30", "16:00"
    };

    private async Task<bool> IsHolidayAsync(DateOnly date)
    {
        return await _db.Holidays.AnyAsync(h =>
            h.HolidayDate == date ||
            (h.IsRecurring && h.HolidayDate.Month == date.Month && h.HolidayDate.Day == date.Day));
    }

    private static bool IsDoctorOnLeave(Doctor doctor, DateOnly date) =>
        doctor.IsOnLeave &&
        (!doctor.LeaveStartDate.HasValue || date >= doctor.LeaveStartDate.Value) &&
        (!doctor.LeaveEndDate.HasValue || date <= doctor.LeaveEndDate.Value);

    /// <summary>Computes valid open slots for a doctor on a given date honoring schedules, leave, holidays, and existing bookings.</summary>
    public async Task<List<string>> GetAvailableSlotsAsync(int doctorId, DateOnly date)
    {
        var today = HospitalClock.Today;
        if (date < today) return new List<string>();
        if (await IsHolidayAsync(date)) return new List<string>();

        var doctor = await _db.Doctors.FirstOrDefaultAsync(d => d.Id == doctorId && d.IsActive);
        if (doctor == null || IsDoctorOnLeave(doctor, date)) return new List<string>();

        var schedule = await _db.DoctorSchedules
            .FirstOrDefaultAsync(s => s.DoctorId == doctorId && s.DayOfWeek == date.DayOfWeek);

        List<string> candidateSlots;
        if (schedule != null)
        {
            if (!schedule.IsWorkingDay) return new List<string>();
            candidateSlots = GenerateSlots(schedule.StartTime, schedule.EndTime, schedule.SlotDurationMinutes);
        }
        else
        {
            candidateSlots = DefaultTimeSlots.ToList();
        }

        var taken = await _db.Appointments
            .Where(a => a.DoctorId == doctorId && a.AppointmentDate == date && a.Status != AppointmentStatus.Cancelled)
            .Select(a => a.TimeSlot)
            .ToListAsync();

        var nowTime = TimeOnly.FromDateTime(HospitalClock.LocalNow);
        return candidateSlots
            .Where(slot => !taken.Contains(slot))
            .Where(slot => date > today || (TimeOnly.TryParse(slot, out var t) && t > nowTime))
            .ToList();
    }

    private static List<string> GenerateSlots(string startStr, string endStr, int durationMin)
    {
        var list = new List<string>();
        if (!TimeOnly.TryParse(startStr, out var start) || !TimeOnly.TryParse(endStr, out var end))
            return DefaultTimeSlots.ToList();
        durationMin = Math.Clamp(durationMin, 10, 120);
        var cur = start;
        while (cur.AddMinutes(durationMin) <= end)
        {
            // Skip standard lunch break 12:30-13:30 if slot falls inside it
            if (!(cur >= new TimeOnly(12, 30) && cur < new TimeOnly(13, 30)))
                list.Add(cur.ToString("HH:mm"));
            cur = cur.AddMinutes(durationMin);
        }
        return list.Count > 0 ? list : DefaultTimeSlots.ToList();
    }

    public async Task<(bool Success, string MessageKey, Appointment? Appointment)> BookAppointmentAsync(
        BookAppointmentInput input, string preferredLang = "en", int? knownPatientId = null)
    {
        var today = HospitalClock.Today;
        if (input.AppointmentDate < today)
            return (false, "PastDateBookingError", null);

        if (input.AppointmentDate == today && TimeOnly.TryParse(input.TimeSlot, out var slotTime))
        {
            if (slotTime <= TimeOnly.FromDateTime(HospitalClock.LocalNow))
                return (false, "PastDateBookingError", null);
        }

        using var _ = await _slotLock.AcquireLockAsync(input.DoctorId, input.AppointmentDate, input.TimeSlot);

        if (await IsHolidayAsync(input.AppointmentDate))
            return (false, "HolidayClosedError", null);

        var doctor = await _db.Doctors
            .Include(d => d.Department)
            .FirstOrDefaultAsync(d => d.Id == input.DoctorId);

        if (doctor == null || doctor.Department == null || !doctor.IsActive)
            return (false, "DoctorUnavailable", null);

        if (IsDoctorOnLeave(doctor, input.AppointmentDate))
            return (false, "DoctorOnLeaveError", null);

        var availableSlots = await GetAvailableSlotsAsync(doctor.Id, input.AppointmentDate);
        if (!availableSlots.Contains(input.TimeSlot))
            return (false, "SlotAlreadyTaken", null);

        var settings = await _db.SystemSettings.FirstOrDefaultAsync();
        var maxPerDoctor = settings?.MaxQueuePerDoctor ?? 40;
        var dailyCount = await _db.Appointments.CountAsync(a =>
            a.DoctorId == doctor.Id && a.AppointmentDate == input.AppointmentDate && a.Status != AppointmentStatus.Cancelled);
        if (dailyCount >= maxPerDoctor)
            return (false, "DoctorQueueFullError", null);

        Patient? patient = null;
        if (knownPatientId.HasValue && knownPatientId.Value > 0)
        {
            patient = await _db.Patients.FindAsync(knownPatientId.Value);
        }
        else
        {
            var normalizedPhone = HospitalClock.NormalizePhone(input.PhoneNumber);
            var fullName = input.FullName.Trim();
            // Match strictly on BOTH phone AND name so family members sharing a phone never overwrite each other!
            patient = await _db.Patients.FirstOrDefaultAsync(p =>
                p.PhoneNumber == normalizedPhone && p.FullName.ToLower() == fullName.ToLower());

            if (patient == null)
            {
                patient = new Patient
                {
                    MedicalRecordNumber = await _codes.NextMrnAsync(),
                    FullName = fullName,
                    PhoneNumber = normalizedPhone,
                    Email = string.IsNullOrWhiteSpace(input.Email) ? null : input.Email.Trim().ToLowerInvariant(),
                    PreferredLanguage = preferredLang
                };
                _db.Patients.Add(patient);
                await _db.SaveChangesAsync();
            }
        }

        if (patient == null)
            return (false, "InvalidInputError", null);

        var appointment = new Appointment
        {
            ReferenceCode = await _codes.NextAppointmentCodeAsync(),
            PatientId = patient.Id,
            DoctorId = doctor.Id,
            DepartmentId = doctor.DepartmentId,
            AppointmentDate = input.AppointmentDate,
            TimeSlot = input.TimeSlot,
            Reason = input.Reason?.Trim(),
            CoverageType = input.CoverageType,
            Status = AppointmentStatus.Booked
        };

        _db.Appointments.Add(appointment);
        await _db.SaveChangesAsync();

        if (AppointmentBooked != null)
        {
            await AppointmentBooked.Invoke(this, new AppointmentBookedEventArgs
            {
                AppointmentId = appointment.Id,
                ReferenceCode = appointment.ReferenceCode,
                PatientName = patient.FullName,
                DoctorNameEn = doctor.FullNameEn,
                DoctorNameAm = doctor.FullNameAm,
                DepartmentCode = doctor.Department.Code,
                AppointmentDate = appointment.AppointmentDate,
                TimeSlot = appointment.TimeSlot,
                BookedAt = DateTime.UtcNow
            });
        }

        return (true, "BookingSuccess", appointment);
    }

    public async Task<bool> CancelAppointmentAsync(int appointmentId)
    {
        var appointment = await _db.Appointments
            .Include(a => a.Patient)
            .FirstOrDefaultAsync(a => a.Id == appointmentId);

        if (appointment == null || appointment.Status is AppointmentStatus.Cancelled or AppointmentStatus.Completed)
            return false;

        appointment.Status = AppointmentStatus.Cancelled;
        await _db.SaveChangesAsync();

        if (AppointmentCancelled != null)
        {
            await AppointmentCancelled.Invoke(this, new AppointmentCancelledEventArgs
            {
                AppointmentId = appointment.Id,
                ReferenceCode = appointment.ReferenceCode,
                PatientName = appointment.Patient?.FullName ?? "Patient",
                DoctorId = appointment.DoctorId,
                AppointmentDate = appointment.AppointmentDate,
                TimeSlot = appointment.TimeSlot,
                CancelledAt = DateTime.UtcNow
            });
        }

        return true;
    }

    public async Task<(bool Success, string MessageKey)> RescheduleAppointmentAsync(int appointmentId, DateOnly newDate, string newSlot)
    {
        var today = HospitalClock.Today;
        if (newDate < today)
            return (false, "PastDateBookingError");

        var appointment = await _db.Appointments
            .Include(a => a.Patient)
            .Include(a => a.Doctor)
                .ThenInclude(d => d!.Department)
            .FirstOrDefaultAsync(a => a.Id == appointmentId);

        if (appointment == null || appointment.Status != AppointmentStatus.Booked || appointment.Doctor == null)
            return (false, "SlotAlreadyTaken");

        if (!appointment.Doctor.IsActive)
            return (false, "DoctorUnavailable");

        if (await IsHolidayAsync(newDate))
            return (false, "HolidayClosedError");

        if (IsDoctorOnLeave(appointment.Doctor, newDate))
            return (false, "DoctorOnLeaveError");

        using var _ = await _slotLock.AcquireLockAsync(appointment.DoctorId, newDate, newSlot);

        var openSlots = await GetAvailableSlotsAsync(appointment.DoctorId, newDate);
        if (!openSlots.Contains(newSlot))
            return (false, "SlotAlreadyTaken");

        appointment.AppointmentDate = newDate;
        appointment.TimeSlot = newSlot;
        appointment.ReminderSent = false;
        await _db.SaveChangesAsync();

        if (AppointmentBooked != null && appointment.Doctor.Department != null)
        {
            await AppointmentBooked.Invoke(this, new AppointmentBookedEventArgs
            {
                AppointmentId = appointment.Id,
                ReferenceCode = appointment.ReferenceCode,
                PatientName = appointment.Patient?.FullName ?? "Patient",
                DoctorNameEn = appointment.Doctor.FullNameEn,
                DoctorNameAm = appointment.Doctor.FullNameAm,
                DepartmentCode = appointment.Doctor.Department.Code,
                AppointmentDate = newDate,
                TimeSlot = newSlot,
                BookedAt = DateTime.UtcNow
            });
        }

        return (true, "RescheduleSuccess");
    }

    public async Task<(bool Success, QueueTicket? Ticket, string ErrorKey)> CheckInAppointmentAsync(
        int appointmentId, PriorityLevel priority = PriorityLevel.Normal, bool insuranceVerifiedByStaff = false)
    {
        var today = HospitalClock.Today;
        var appointment = await _db.Appointments
            .Include(a => a.Patient)
            .Include(a => a.Doctor)
                .ThenInclude(d => d!.Department)
            .FirstOrDefaultAsync(a => a.Id == appointmentId);

        if (appointment == null || appointment.Status != AppointmentStatus.Booked || appointment.Doctor?.Department == null)
            return (false, null, "InvalidInputError");

        if (appointment.AppointmentDate != today)
            return (false, null, "CheckInWrongDateError");

        if (!appointment.Doctor.IsActive || IsDoctorOnLeave(appointment.Doctor, today))
            return (false, null, "DoctorUnavailable");

        appointment.Status = AppointmentStatus.CheckedIn;

        var deptCode = appointment.Doctor.Department.Code;
        var ticketNumber = await _codes.NextDailyTicketNumberAsync(appointment.DepartmentId, deptCode, today);

        var patientVerified = appointment.Patient?.IsInsuranceVerified == true || insuranceVerifiedByStaff;
        var ticket = new QueueTicket
        {
            TicketNumber = ticketNumber,
            VisitDate = today,
            PatientId = appointment.PatientId,
            DoctorId = appointment.DoctorId,
            DepartmentId = appointment.DepartmentId,
            AppointmentId = appointment.Id,
            Priority = priority,
            Status = QueueStatus.Waiting,
            IsWalkIn = false,
            CoverageType = appointment.CoverageType,
            PaymentStatus = QueueTicket.InitialPaymentStatus(appointment.CoverageType),
            IsInsuranceVerifiedByStaff = appointment.CoverageType == CoverageType.FreeInsurance && patientVerified,
            RoomNumber = appointment.Doctor.RoomNumber,
            JoinedAt = DateTime.UtcNow
        };

        _db.QueueTickets.Add(ticket);
        await _db.SaveChangesAsync();

        if (PatientCheckedIn != null)
        {
            await PatientCheckedIn.Invoke(this, new PatientCheckedInEventArgs
            {
                TicketId = ticket.Id,
                TicketNumber = ticket.TicketNumber,
                PatientName = appointment.Patient?.FullName ?? "Patient",
                DoctorId = ticket.DoctorId,
                DepartmentCode = deptCode,
                RoomNumber = ticket.RoomNumber,
                Priority = ticket.Priority,
                IsWalkIn = false,
                CheckedInAt = ticket.JoinedAt
            });
        }

        return (true, ticket, string.Empty);
    }
}
