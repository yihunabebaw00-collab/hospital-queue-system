using HospitalQueueSystem.Data;
using HospitalQueueSystem.Events;
using HospitalQueueSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Services;

public class QueueService
{
    private readonly ApplicationDbContext _db;

    public event AsyncEventHandler<PatientCheckedInEventArgs>? PatientCheckedIn;
    public event AsyncEventHandler<PatientCalledEventArgs>? PatientCalled;
    public event AsyncEventHandler<QueueUpdatedEventArgs>? QueueUpdated;

    public QueueService(ApplicationDbContext db, NotificationEventHandler notificationHandler)
    {
        _db = db;

        PatientCheckedIn += notificationHandler.OnPatientCheckedInAsync;
        PatientCalled += notificationHandler.OnPatientCalledAsync;
        QueueUpdated += notificationHandler.OnQueueUpdatedAsync;
    }

    public async Task<QueueTicket?> IssueWalkInTicketAsync(WalkInInput input, string preferredLang = "en")
    {
        var doctor = await _db.Doctors
            .Include(d => d.Department)
            .FirstOrDefaultAsync(d => d.Id == input.DoctorId);

        if (doctor?.Department == null)
            return null;

        var patient = await _db.Patients.FirstOrDefaultAsync(p => p.PhoneNumber == input.PhoneNumber.Trim());
        if (patient == null)
        {
            var mrnCount = await _db.Patients.CountAsync() + 1001;
            patient = new Patient
            {
                MedicalRecordNumber = $"MRN-{mrnCount}-{Random.Shared.Next(10, 99)}",
                FullName = input.FullName.Trim(),
                PhoneNumber = input.PhoneNumber.Trim(),
                PreferredLanguage = preferredLang
            };
            _db.Patients.Add(patient);
            await _db.SaveChangesAsync();
        }

        var deptCode = doctor.Department.Code;
        var nextSeq = await _db.QueueTickets.CountAsync(q => q.DepartmentId == doctor.DepartmentId) + 1;
        var ticketNumber = $"{deptCode}-{nextSeq:D3}";
        while (await _db.QueueTickets.AnyAsync(q => q.TicketNumber == ticketNumber))
        {
            nextSeq++;
            ticketNumber = $"{deptCode}-{nextSeq:D3}";
        }

        var ticket = new QueueTicket
        {
            TicketNumber = ticketNumber,
            PatientId = patient.Id,
            DoctorId = doctor.Id,
            DepartmentId = doctor.DepartmentId,
            Priority = input.Priority,
            Status = QueueStatus.Waiting,
            IsWalkIn = true,
            CoverageType = input.CoverageType,
            PaymentStatus = QueueTicket.InitialPaymentStatus(input.CoverageType),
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

        return ticket;
    }

    public async Task<(bool Success, string MessageKey, QueueTicket? Ticket)> CallNextPatientAsync(int doctorId)
    {
        var doctor = await _db.Doctors
            .Include(d => d.Department)
            .FirstOrDefaultAsync(d => d.Id == doctorId);

        if (doctor?.Department == null)
            return (false, "NoWaitingPatients", null);

        if (doctor.IsQueuePaused)
            return (false, "QueuePausedError", null);

        // Complete any currently active ticket for this doctor before calling next
        var active = await _db.QueueTickets
            .Include(q => q.Appointment)
            .Where(q => q.DoctorId == doctorId &&
                        (q.Status == QueueStatus.Called || q.Status == QueueStatus.InConsultation))
            .ToListAsync();

        foreach (var item in active)
        {
            // A "with payment" patient who has not paid is never completed silently:
            // they are sent to Finance and only come back to the queue once payment is confirmed.
            if (item.RequiresPaymentBeforeTreatment)
            {
                item.Status = QueueStatus.AwaitingPayment;
                item.PaymentStatus = QueuePaymentStatus.Pending;
                continue;
            }

            item.Status = QueueStatus.Completed;
            item.CompletedAt = DateTime.UtcNow;
            if (item.Appointment != null)
                item.Appointment.Status = AppointmentStatus.Completed;
        }

        // Priority Queue: Emergency > Urgent > Normal, then FIFO JoinedAt
        var nextTicket = await _db.QueueTickets
            .Include(q => q.Patient)
            .Where(q => q.DoctorId == doctorId && q.Status == QueueStatus.Waiting)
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

        // Rule: a "with payment" patient cannot be treated (consultation / completed)
        // until Finance has confirmed the payment.
        if ((newStatus is QueueStatus.InConsultation or QueueStatus.Completed) && ticket.RequiresPaymentBeforeTreatment)
            return false;

        ticket.Status = newStatus;
        if (newStatus is QueueStatus.Completed or QueueStatus.NoShow or QueueStatus.Cancelled or QueueStatus.Skipped)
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
                    _ => ticket.Appointment.Status
                };
            }
        }

        await _db.SaveChangesAsync();

        if (QueueUpdated != null)
        {
            await QueueUpdated.Invoke(this, new QueueUpdatedEventArgs
            {
                Reason = $"Ticket{newStatus}",
                DepartmentCode = ticket.Department?.Code ?? string.Empty,
                TicketNumber = ticket.TicketNumber,
                DescriptionEn = $"Ticket {ticket.TicketNumber} status changed to {newStatus}.",
                DescriptionAm = $"የትኬት {ticket.TicketNumber} ሁኔታ ወደ {newStatus} ተቀይሯል።",
                TriggeredBy = triggeredBy
            });
        }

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

    /// <summary>Doctor refers a "with payment" patient to Finance. Free-insurance patients are never referred.</summary>
    public async Task<(bool Success, string MessageKey)> ReferToFinanceAsync(int ticketId, int doctorId, string triggeredBy)
    {
        var ticket = await _db.QueueTickets
            .Include(q => q.Department)
            .FirstOrDefaultAsync(q => q.Id == ticketId && q.DoctorId == doctorId);

        if (ticket == null)
            return (false, "InvalidInputError");

        if (ticket.CoverageType != CoverageType.WithPayment)
            return (false, "FreeInsuranceNoFinanceError");

        if (ticket.PaymentStatus == QueuePaymentStatus.Paid)
            return (false, "AlreadyPaidError");

        if (ticket.Status is not (QueueStatus.Called or QueueStatus.InConsultation or QueueStatus.Waiting))
            return (false, "InvalidInputError");

        ticket.Status = QueueStatus.AwaitingPayment;
        ticket.PaymentStatus = QueuePaymentStatus.Pending;
        await _db.SaveChangesAsync();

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

    /// <summary>Called by Finance after a consultation invoice linked to a ticket is paid.</summary>
    public async Task<bool> MarkTicketPaidAsync(string ticketNumber, string triggeredBy)
    {
        var ticket = await _db.QueueTickets
            .Include(q => q.Department)
            .FirstOrDefaultAsync(q => q.TicketNumber == ticketNumber && q.CoverageType == CoverageType.WithPayment);

        if (ticket == null || ticket.PaymentStatus == QueuePaymentStatus.Paid)
            return false;

        ticket.PaymentStatus = QueuePaymentStatus.Paid;
        // Return the patient to the doctor's queue (original JoinedAt keeps their place).
        if (ticket.Status == QueueStatus.AwaitingPayment)
            ticket.Status = QueueStatus.Waiting;

        await _db.SaveChangesAsync();

        await RaiseQueueUpdatedAsync(ticket, "TicketPaymentConfirmed",
            $"Payment confirmed for ticket {ticket.TicketNumber}; patient is back in the doctor's queue.",
            $"ለትኬት {ticket.TicketNumber} ክፍያ ተረጋግጧል፤ ታካሚው ወደ ዶክተሩ ወረፋ ተመልሷል።", triggeredBy);
        return true;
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
            q.Status == QueueStatus.Waiting &&
            (q.Priority > ticket.Priority ||
             (q.Priority == ticket.Priority && q.JoinedAt < ticket.JoinedAt)));
    }
}
