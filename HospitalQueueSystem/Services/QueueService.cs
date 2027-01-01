using HospitalQueueSystem.Data;
using HospitalQueueSystem.Events;
using HospitalQueueSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Services;

public class QueueService
{
    private readonly ApplicationDbContext _db;
    private readonly CodeGenerator _codes;

    public event AsyncEventHandler<PatientCheckedInEventArgs>? PatientCheckedIn;
    public event AsyncEventHandler<PatientCalledEventArgs>? PatientCalled;
    public event AsyncEventHandler<QueueUpdatedEventArgs>? QueueUpdated;

    public QueueService(ApplicationDbContext db, CodeGenerator codes, NotificationEventHandler notificationHandler)
    {
        _db = db;
        _codes = codes;

        PatientCheckedIn += notificationHandler.OnPatientCheckedInAsync;
        PatientCalled += notificationHandler.OnPatientCalledAsync;
        QueueUpdated += notificationHandler.OnQueueUpdatedAsync;
    }

    public async Task<(bool Success, string ErrorKey, QueueTicket? Ticket)> IssueWalkInTicketAsync(
        WalkInInput input, string preferredLang = "en", bool insuranceVerifiedByStaff = false)
    {
        var today = HospitalClock.Today;
        var settings = await _db.SystemSettings.FirstOrDefaultAsync();
        if (settings != null && !settings.AllowWalkIns)
            return (false, "WalkInsDisabledError", null);

        var doctor = await _db.Doctors
            .Include(d => d.Department)
            .FirstOrDefaultAsync(d => d.Id == input.DoctorId);

        if (doctor?.Department == null || !doctor.IsActive || doctor.IsOnLeave)
            return (false, "DoctorUnavailable", null);

        var maxPerDoctor = settings?.MaxQueuePerDoctor ?? 40;
        var todayTickets = await _db.QueueTickets.CountAsync(q =>
            q.DoctorId == doctor.Id && q.VisitDate == today &&
            q.Status != QueueStatus.Cancelled && q.Status != QueueStatus.Expired);
        if (todayTickets >= maxPerDoctor)
            return (false, "DoctorQueueFullError", null);

        var normalizedPhone = HospitalClock.NormalizePhone(input.PhoneNumber);
        var fullName = input.FullName.Trim();

        // Match strictly on Phone + FullName to prevent overwriting a relative's record
        var patient = await _db.Patients.FirstOrDefaultAsync(p =>
            p.PhoneNumber == normalizedPhone && p.FullName.ToLower() == fullName.ToLower());

        if (patient == null)
        {
            patient = new Patient
            {
                MedicalRecordNumber = await _codes.NextMrnAsync(),
                FullName = fullName,
                PhoneNumber = normalizedPhone,
                PreferredLanguage = preferredLang
            };
            _db.Patients.Add(patient);
            await _db.SaveChangesAsync();
        }

        var deptCode = doctor.Department.Code;
        var ticketNumber = await _codes.NextDailyTicketNumberAsync(doctor.DepartmentId, deptCode, today);

        var ticket = new QueueTicket
        {
            TicketNumber = ticketNumber,
            VisitDate = today,
            PatientId = patient.Id,
            DoctorId = doctor.Id,
            DepartmentId = doctor.DepartmentId,
            Priority = input.Priority,
            Status = QueueStatus.Waiting,
            IsWalkIn = true,
            CoverageType = input.CoverageType,
            PaymentStatus = QueueTicket.InitialPaymentStatus(input.CoverageType),
            IsInsuranceVerifiedByStaff = input.CoverageType == CoverageType.FreeInsurance && (insuranceVerifiedByStaff || patient.IsInsuranceVerified),
            RoomNumber = doctor.RoomNumber,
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
                PatientName = patient.FullName,
                DoctorId = doctor.Id,
                DepartmentCode = deptCode,
                RoomNumber = ticket.RoomNumber,
                Priority = ticket.Priority,
                IsWalkIn = true,
                CheckedInAt = ticket.JoinedAt
            });
        }

        return (true, string.Empty, ticket);
    }

    public async Task<(bool Success, string MessageKey, QueueTicket? Ticket)> CallNextPatientAsync(int doctorId, bool completeCurrent = false)
    {
        var today = HospitalClock.Today;
        var doctor = await _db.Doctors
            .Include(d => d.Department)
            .FirstOrDefaultAsync(d => d.Id == doctorId);

        if (doctor?.Department == null || !doctor.IsActive)
            return (false, "DoctorUnavailable", null);

        if (doctor.IsQueuePaused)
            return (false, "QueuePausedError", null);

        // Safety fix: Do NOT silently mark an active/unanswered patient as Completed!
        var active = await _db.QueueTickets
            .Include(q => q.Appointment)
            .Where(q => q.DoctorId == doctorId &&
                        q.VisitDate == today &&
                        (q.Status == QueueStatus.Called || q.Status == QueueStatus.InConsultation))
            .ToListAsync();

        if (active.Count > 0)
        {
            if (!completeCurrent)
                return (false, "ActivePatientExistsError", active.First());

            foreach (var item in active)
            {
                if (item.RequiresPaymentBeforeTreatment)
                {
                    item.Status = QueueStatus.AwaitingPayment;
                    item.PaymentStatus = QueuePaymentStatus.Pending;
                    item.ConcurrencyToken = Guid.NewGuid();
                    continue;
                }

                // Only complete patients actually in consultation; un-answered Called patients become NoShow
                if (item.Status == QueueStatus.InConsultation)
                {
                    item.Status = QueueStatus.Completed;
                    if (item.Appointment != null) item.Appointment.Status = AppointmentStatus.Completed;
                }
                else
                {
                    item.Status = QueueStatus.NoShow;
                    if (item.Appointment != null) item.Appointment.Status = AppointmentStatus.NoShow;
                }
                item.CompletedAt = DateTime.UtcNow;
                item.ConcurrencyToken = Guid.NewGuid();
            }
        }

        // Priority Queue: Emergency > Urgent > Normal, then FIFO JoinedAt (today only!)
        var nextTicket = await _db.QueueTickets
            .Include(q => q.Patient)
            .Where(q => q.DoctorId == doctorId && q.VisitDate == today && q.Status == QueueStatus.Waiting)
            .OrderByDescending(q => q.Priority)
            .ThenBy(q => q.JoinedAt)
            .FirstOrDefaultAsync();

        if (nextTicket == null)
        {
            await _db.SaveChangesAsync();
            return (false, "NoWaitingPatients", null);
        }

        nextTicket.Status = QueueStatus.Called;
        nextTicket.CalledAt = DateTime.UtcNow;
        nextTicket.ConcurrencyToken = Guid.NewGuid();
        await _db.SaveChangesAsync();

        if (PatientCalled != null)
        {
            await PatientCalled.Invoke(this, new PatientCalledEventArgs
            {
                TicketId = nextTicket.Id,
                TicketNumber = nextTicket.TicketNumber,
                PatientName = nextTicket.Patient?.FullName ?? "Patient",
                DoctorId = doctor.Id,
                DoctorNameEn = doctor.FullNameEn,
                DoctorNameAm = doctor.FullNameAm,
                DepartmentCode = doctor.Department.Code,
                DepartmentNameEn = doctor.Department.NameEn,
                DepartmentNameAm = doctor.Department.NameAm,
                RoomNumber = nextTicket.RoomNumber,
                Priority = nextTicket.Priority,
                CalledAt = nextTicket.CalledAt.Value
            });
        }

        return (true, "PatientCalled", nextTicket);
    }

    public async Task<bool> UpdateTicketStatusAsync(int ticketId, QueueStatus newStatus, string triggeredBy)
    {
        var ticket = await _db.QueueTickets
            .Include(q => q.Department)
            .Include(q => q.Appointment)
            .FirstOrDefaultAsync(q => q.Id == ticketId);

        if (ticket == null)
            return false;

        if ((newStatus is QueueStatus.InConsultation or QueueStatus.Completed) && ticket.RequiresPaymentBeforeTreatment)
            return false;

        ticket.Status = newStatus;
        ticket.ConcurrencyToken = Guid.NewGuid();

        if (newStatus is QueueStatus.Completed or QueueStatus.NoShow or QueueStatus.Cancelled or QueueStatus.Skipped or QueueStatus.Expired)
        {
            ticket.CompletedAt = DateTime.UtcNow;
            if (ticket.Appointment != null)
            {
                ticket.Appointment.Status = newStatus switch
                {
                    QueueStatus.Completed => AppointmentStatus.Completed,
                    QueueStatus.NoShow => AppointmentStatus.NoShow,
                    QueueStatus.Cancelled => AppointmentStatus.Cancelled,
                    QueueStatus.Skipped => AppointmentStatus.NoShow,
                    QueueStatus.Expired => AppointmentStatus.NoShow,
                    _ => ticket.Appointment.Status
                };
            }
        }

        await _db.SaveChangesAsync();
        await RaiseQueueUpdatedAsync(ticket, $"Ticket{newStatus}",
            $"Ticket {ticket.TicketNumber} status changed to {newStatus}.",
            $"የትኬት {ticket.TicketNumber} ሁኔታ ወደ {newStatus} ተቀይሯል።", triggeredBy);

        return true;
    }

    public async Task<bool> ToggleDoctorPauseAsync(int doctorId)
    {
        var doctor = await _db.Doctors
            .Include(d => d.Department)
            .FirstOrDefaultAsync(d => d.Id == doctorId);

        if (doctor == null)
            return false;

        doctor.IsQueuePaused = !doctor.IsQueuePaused;
        await _db.SaveChangesAsync();

        if (QueueUpdated != null)
        {
            var stateEn = doctor.IsQueuePaused ? "paused" : "resumed";
            var stateAm = doctor.IsQueuePaused ? "ቆሟል" : "ቀጥሏል";
            await QueueUpdated.Invoke(this, new QueueUpdatedEventArgs
            {
                Reason = doctor.IsQueuePaused ? "QueuePaused" : "QueueResumed",
                DepartmentCode = doctor.Department?.Code ?? string.Empty,
                DescriptionEn = $"{doctor.FullNameEn} {stateEn} their queue.",
                DescriptionAm = $"{doctor.FullNameAm} ወረፋቸውን {stateAm}።",
                TriggeredBy = doctor.FullNameEn
            });
        }

        return true;
    }

    public async Task<(bool Success, string MessageKey)> ReferToFinanceAsync(int ticketId, int doctorId, string triggeredBy)
    {
        var ticket = await _db.QueueTickets
            .Include(q => q.Department)
            .FirstOrDefaultAsync(q => q.Id == ticketId && q.DoctorId == doctorId);

        if (ticket == null)
            return (false, "InvalidInputError");

        if (ticket.CoverageType == CoverageType.FreeInsurance && ticket.IsInsuranceVerifiedByStaff)
            return (false, "FreeInsuranceNoFinanceError");

        if (ticket.PaymentStatus == QueuePaymentStatus.Paid)
            return (false, "AlreadyPaidError");

        if (ticket.Status is not (QueueStatus.Called or QueueStatus.InConsultation or QueueStatus.Waiting))
            return (false, "InvalidInputError");

        ticket.Status = QueueStatus.AwaitingPayment;
        ticket.PaymentStatus = QueuePaymentStatus.Pending;
        ticket.ConcurrencyToken = Guid.NewGuid();

        _db.Notifications.Add(new NotificationRecord
        {
            TitleEn = $"Patient referred for payment: {ticket.TicketNumber}",
            TitleAm = $"ለክፍያ የተላከ ታካሚ: {ticket.TicketNumber}",
            MessageEn = $"Ticket {ticket.TicketNumber} was referred by the doctor. Please create the consultation invoice and confirm payment.",
            MessageAm = $"ትኬት {ticket.TicketNumber} በዶክተሩ ወደ ፋይናንስ ተልኳል። እባክዎ ደረሰኝ ፈጥረው ክፍያውን ያረጋግጡ።",
            IsBroadcast = false,
            TargetRole = UserRole.FinanceOfficer,
            Channel = "Event:referredToFinance",
            SentBy = triggeredBy,
            SentAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();

        await RaiseQueueUpdatedAsync(ticket, "TicketReferredToFinance",
            $"Ticket {ticket.TicketNumber} referred to Finance for payment.",
            $"ትኬት {ticket.TicketNumber} ለክፍያ ወደ ፋይናንስ ተልኳል።", triggeredBy);

        return (true, "ReferredToFinanceSuccess");
    }

    public async Task<bool> MarkTicketPaidAsync(string ticketNumber, string triggeredBy)
    {
        var ticket = await _db.QueueTickets
            .Include(q => q.Department)
            .FirstOrDefaultAsync(q => q.TicketNumber == ticketNumber);

        if (ticket == null || ticket.PaymentStatus == QueuePaymentStatus.Paid)
            return false;

        ticket.PaymentStatus = QueuePaymentStatus.Paid;
        ticket.ConcurrencyToken = Guid.NewGuid();
        if (ticket.Status == QueueStatus.AwaitingPayment)
            ticket.Status = QueueStatus.Waiting;

        await _db.SaveChangesAsync();

        await RaiseQueueUpdatedAsync(ticket, "TicketPaymentConfirmed",
            $"Payment confirmed for ticket {ticket.TicketNumber}; patient is back in the doctor's queue.",
            $"ለትኬት {ticket.TicketNumber} ክፍያ ተረጋግጧል፤ ታካሚው ወደ ዶክተሩ ወረፋ ተመልሷል።", triggeredBy);
        return true;
    }

    /// <summary>When Finance cancels a consultation invoice, return the ticket to Waiting (NotRequested) instead of leaving it stuck.</summary>
    public async Task ReleaseCancelledConsultationTicketAsync(string ticketNumber, string triggeredBy)
    {
        var ticket = await _db.QueueTickets
            .Include(q => q.Department)
            .FirstOrDefaultAsync(q => q.TicketNumber == ticketNumber && q.Status == QueueStatus.AwaitingPayment);

        if (ticket == null) return;

        ticket.Status = QueueStatus.Cancelled;
        ticket.PaymentStatus = QueuePaymentStatus.NotRequested;
        ticket.CompletedAt = DateTime.UtcNow;
        ticket.ConcurrencyToken = Guid.NewGuid();
        await _db.SaveChangesAsync();

        await RaiseQueueUpdatedAsync(ticket, "TicketCancelled",
            $"Consultation invoice cancelled for ticket {ticket.TicketNumber}; ticket closed.",
            $"የትኬት {ticket.TicketNumber} የምርመራ ደረሰኝ ስለተሰረዘ ትኬቱ ተዘግቷል።", triggeredBy);
    }

    private async Task RaiseQueueUpdatedAsync(QueueTicket ticket, string reason, string en, string am, string triggeredBy)
    {
        if (QueueUpdated == null) return;
        await QueueUpdated.Invoke(this, new QueueUpdatedEventArgs
        {
            Reason = reason,
            DepartmentCode = ticket.Department?.Code ?? string.Empty,
            TicketNumber = ticket.TicketNumber,
            DescriptionEn = en,
            DescriptionAm = am,
            TriggeredBy = triggeredBy
        });
    }

    public async Task<int> GetPatientsAheadCountAsync(QueueTicket ticket)
    {
        if (ticket.Status != QueueStatus.Waiting)
            return 0;

        return await _db.QueueTickets.CountAsync(q =>
            q.DoctorId == ticket.DoctorId &&
            q.VisitDate == ticket.VisitDate &&
            q.Status == QueueStatus.Waiting &&
            (q.Priority > ticket.Priority ||
             (q.Priority == ticket.Priority && q.JoinedAt < ticket.JoinedAt)));
    }
}
