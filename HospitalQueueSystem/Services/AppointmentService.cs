using HospitalQueueSystem.Data;
using HospitalQueueSystem.Events;
using HospitalQueueSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Services;

public class AppointmentService
{
    private readonly ApplicationDbContext _db;
    private readonly SlotLockService _slotLock;

    public event AsyncEventHandler<AppointmentBookedEventArgs>? AppointmentBooked;
    public event AsyncEventHandler<AppointmentCancelledEventArgs>? AppointmentCancelled;
    public event AsyncEventHandler<PatientCheckedInEventArgs>? PatientCheckedIn;

    public AppointmentService(
        ApplicationDbContext db,
        SlotLockService slotLock,
        NotificationEventHandler notificationHandler)
    {
        _db = db;
        _slotLock = slotLock;

        AppointmentBooked += notificationHandler.OnAppointmentBookedAsync;
        AppointmentCancelled += notificationHandler.OnAppointmentCancelledAsync;
        PatientCheckedIn += notificationHandler.OnPatientCheckedInAsync;
    }

    public static readonly string[] DefaultTimeSlots =
    {
        "08:30", "09:00", "09:30", "10:00", "10:30",
        "11:00", "11:30", "14:00", "14:30", "15:00", "15:30", "16:00"
    };

    public async Task<(bool Success, string MessageKey, Appointment? Appointment)> BookAppointmentAsync(BookAppointmentInput input, string preferredLang = "en")
    {
        using var _ = await _slotLock.AcquireLockAsync(input.DoctorId, input.AppointmentDate, input.TimeSlot);

        var isHoliday = await _db.Holidays.AnyAsync(h => h.HolidayDate == input.AppointmentDate);
        if (isHoliday)
            return (false, "HolidayClosedError", null);

        var doctor = await _db.Doctors
            .Include(d => d.Department)
            .FirstOrDefaultAsync(d => d.Id == input.DoctorId);

        if (doctor == null || doctor.Department == null || !doctor.IsActive)
            return (false, "DoctorUnavailable", null);

        if (doctor.IsOnLeave &&
            (!doctor.LeaveStartDate.HasValue || input.AppointmentDate >= doctor.LeaveStartDate.Value) &&
            (!doctor.LeaveEndDate.HasValue || input.AppointmentDate <= doctor.LeaveEndDate.Value))
            return (false, "DoctorOnLeaveError", null);

        var slotTaken = await _db.Appointments.AnyAsync(a =>
            a.DoctorId == input.DoctorId &&
            a.AppointmentDate == input.AppointmentDate &&
            a.TimeSlot == input.TimeSlot &&
            a.Status != AppointmentStatus.Cancelled);

        if (slotTaken)
            return (false, "SlotAlreadyTaken", null);

        var patient = await _db.Patients.FirstOrDefaultAsync(p => p.PhoneNumber == input.PhoneNumber.Trim());
        if (patient == null)
        {
            var mrnCount = await _db.Patients.CountAsync() + 1001;
            patient = new Patient
            {
                MedicalRecordNumber = $"MRN-{mrnCount}-{Random.Shared.Next(10, 99)}",
                FullName = input.FullName.Trim(),
                PhoneNumber = input.PhoneNumber.Trim(),
                Email = string.IsNullOrWhiteSpace(input.Email) ? null : input.Email.Trim(),
                PreferredLanguage = preferredLang
            };
            _db.Patients.Add(patient);
            await _db.SaveChangesAsync();
        }
        else if (!string.IsNullOrWhiteSpace(input.FullName))
        {
            patient.FullName = input.FullName.Trim();
            patient.PreferredLanguage = preferredLang;
        }

        var aptCount = await _db.Appointments.CountAsync() + 1001;
        var appointment = new Appointment
        {
            ReferenceCode = $"APT-{aptCount}-{Random.Shared.Next(10, 99)}",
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

        if (appointment == null || appointment.Status == AppointmentStatus.Cancelled)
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
        var appointment = await _db.Appointments
            .Include(a => a.Patient)
            .Include(a => a.Doctor)
                .ThenInclude(d => d!.Department)
            .FirstOrDefaultAsync(a => a.Id == appointmentId);

        if (appointment == null || appointment.Status != AppointmentStatus.Booked)
            return (false, "SlotAlreadyTaken");

        using var _ = await _slotLock.AcquireLockAsync(appointment.DoctorId, newDate, newSlot);

        var conflict = await _db.Appointments.AnyAsync(a =>
            a.Id != appointmentId &&
            a.DoctorId == appointment.DoctorId &&
            a.AppointmentDate == newDate &&
            a.TimeSlot == newSlot &&
            a.Status != AppointmentStatus.Cancelled);

        if (conflict)
            return (false, "SlotAlreadyTaken");

        appointment.AppointmentDate = newDate;
        appointment.TimeSlot = newSlot;
        appointment.ReminderSent = false;
        await _db.SaveChangesAsync();

        if (AppointmentBooked != null && appointment.Doctor?.Department != null)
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

    public async Task<(bool Success, QueueTicket? Ticket)> CheckInAppointmentAsync(int appointmentId, PriorityLevel priority = PriorityLevel.Normal)
    {
        var appointment = await _db.Appointments
            .Include(a => a.Patient)
            .Include(a => a.Doctor)
                .ThenInclude(d => d!.Department)
            .FirstOrDefaultAsync(a => a.Id == appointmentId);

        if (appointment == null || appointment.Status != AppointmentStatus.Booked || appointment.Doctor?.Department == null)
            return (false, null);

        appointment.Status = AppointmentStatus.CheckedIn;

        var deptCode = appointment.Doctor.Department.Code;
        var nextSeq = await _db.QueueTickets.CountAsync(q => q.DepartmentId == appointment.DepartmentId) + 1;
        var ticketNumber = $"{deptCode}-{nextSeq:D3}";
        while (await _db.QueueTickets.AnyAsync(q => q.TicketNumber == ticketNumber))
        {
            nextSeq++;
            ticketNumber = $"{deptCode}-{nextSeq:D3}";
        }

        var ticket = new QueueTicket
        {
            TicketNumber = ticketNumber,
            PatientId = appointment.PatientId,
            DoctorId = appointment.DoctorId,
            DepartmentId = appointment.DepartmentId,
            AppointmentId = appointment.Id,
            Priority = priority,
            Status = QueueStatus.Waiting,
            IsWalkIn = false,
            CoverageType = appointment.CoverageType,
            PaymentStatus = QueueTicket.InitialPaymentStatus(appointment.CoverageType),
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

        return (true, ticket);
    }
}
