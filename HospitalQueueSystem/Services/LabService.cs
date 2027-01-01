using HospitalQueueSystem.Data;
using HospitalQueueSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Services;

/// <summary>Doctor -> (Finance, if paying) -> Laboratory -> back to the same doctor.</summary>
public class LabService
{
    private readonly ApplicationDbContext _db;

    public LabService(ApplicationDbContext db) => _db = db;

    public async Task<(bool Success, string MessageKey)> OrderAsync(int ticketId, int doctorId, string testName, string? note, string actor)
    {
        var ticket = await _db.QueueTickets
            .Include(q => q.Patient)
            .FirstOrDefaultAsync(q => q.Id == ticketId && q.DoctorId == doctorId);

        if (ticket == null || !LabCatalog.Tests.TryGetValue(testName ?? string.Empty, out var price) ||
            ticket.Status is not (QueueStatus.Called or QueueStatus.InConsultation or QueueStatus.AtLaboratory))
            return (false, "InvalidInputError");

        if (ticket.RequiresPaymentBeforeTreatment)
            return (false, "PaymentRequiredBeforeTreatment");

        var paying = ticket.CoverageType == CoverageType.WithPayment;
        var code = $"LAB-{await _db.LabOrders.CountAsync() + 1001}-{Random.Shared.Next(10, 99)}";

        _db.LabOrders.Add(new LabOrder
        {
            OrderCode = code,
            QueueTicketId = ticket.Id,
            PatientId = ticket.PatientId,
            DoctorId = doctorId,
            TestName = testName!,
            ClinicalNote = note?.Trim(),
            Status = paying ? LabOrderStatus.AwaitingPayment : LabOrderStatus.Pending
        });

        if (paying)
        {
            _db.BillingInvoices.Add(new BillingInvoice
            {
                InvoiceNumber = $"INV-{await _db.BillingInvoices.CountAsync() + 1001}-{Random.Shared.Next(10, 99)}",
                PatientId = ticket.PatientId,
                Category = InvoiceCategory.Laboratory,
                Description = $"Lab: {testName} ({code})",
                Amount = price,
                RelatedReferenceCode = code,
                CreatedBy = actor
            });
        }

        ticket.Status = QueueStatus.AtLaboratory;

        Notify(paying ? UserRole.FinanceOfficer : UserRole.LabTechnician, actor,
            $"New lab order {code}", $"አዲስ የላብ ትዕዛዝ {code}",
            $"{ticket.Patient?.FullName}: {testName} ({ticket.TicketNumber})",
            $"{ticket.Patient?.FullName}: {testName} ({ticket.TicketNumber})");

        await _db.SaveChangesAsync();
        return (true, paying ? "LabOrderedPayingSuccess" : "LabOrderedSuccess");
    }

    public async Task MarkPaidAsync(string orderCode, string actor)
    {
        var order = await _db.LabOrders.FirstOrDefaultAsync(o => o.OrderCode == orderCode);
        if (order == null || order.Status != LabOrderStatus.AwaitingPayment)
            return;

        order.Status = LabOrderStatus.Pending;
        Notify(UserRole.LabTechnician, actor,
            $"Lab order paid {orderCode}", $"የላብ ክፍያ ተፈጽሟል {orderCode}",
            $"{order.TestName} is ready to be processed.", $"{order.TestName} ሊሠራ ይችላል።");
        await _db.SaveChangesAsync();
    }

    public async Task<bool> SubmitResultAsync(int orderId, string result, string actor)
    {
        var order = await _db.LabOrders.FirstOrDefaultAsync(o => o.Id == orderId);
        if (order == null || order.Status != LabOrderStatus.Pending || string.IsNullOrWhiteSpace(result))
            return false;

        order.Status = LabOrderStatus.Completed;
        order.Result = result.Trim();
        order.CompletedAt = DateTime.UtcNow;
        order.CompletedBy = actor;
        await _db.SaveChangesAsync();

        await ReturnToDoctorIfDoneAsync(order, actor);
        return true;
    }

    /// <summary>Finance cancelled the lab invoice: drop the order and send the patient back.</summary>
    public async Task CancelAsync(string orderCode, string actor)
    {
        var order = await _db.LabOrders.FirstOrDefaultAsync(o => o.OrderCode == orderCode);
        if (order == null || order.Status != LabOrderStatus.AwaitingPayment)
            return;

        order.Status = LabOrderStatus.Cancelled;
        await _db.SaveChangesAsync();
        await ReturnToDoctorIfDoneAsync(order, actor);
    }

    private async Task ReturnToDoctorIfDoneAsync(LabOrder order, string actor)
    {
        var open = await _db.LabOrders.AnyAsync(o => o.QueueTicketId == order.QueueTicketId &&
            (o.Status == LabOrderStatus.AwaitingPayment || o.Status == LabOrderStatus.Pending));
        if (open)
            return;

        var ticket = await _db.QueueTickets.FirstOrDefaultAsync(q => q.Id == order.QueueTicketId);
        if (ticket == null || ticket.Status != QueueStatus.AtLaboratory)
            return;

        // Original JoinedAt is kept, so the patient does not lose their place.
        ticket.Status = QueueStatus.Waiting;
        var doctorUser = await _db.AppUsers.FirstOrDefaultAsync(u => u.Role == UserRole.Doctor && u.DoctorId == ticket.DoctorId);
        Notify(UserRole.Doctor, actor,
            $"Patient back from laboratory: {ticket.TicketNumber}", $"ታካሚው ከላብ ተመልሷል: {ticket.TicketNumber}",
            "Please review the lab result.", "እባክዎ የላብ ውጤቱን ይመልከቱ።", doctorUser?.Id);
        await _db.SaveChangesAsync();
    }

    private void Notify(UserRole role, string actor, string titleEn, string titleAm, string en, string am, int? userId = null) =>
        _db.Notifications.Add(new NotificationRecord
        {
            TitleEn = titleEn,
            TitleAm = titleAm,
            MessageEn = en,
            MessageAm = am,
            IsBroadcast = false,
            TargetRole = role,
            TargetUserId = userId,
            Channel = "Event:laboratory",
            SentBy = actor,
            SentAt = DateTime.UtcNow
        });
}
