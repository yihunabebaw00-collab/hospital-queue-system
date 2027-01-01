using HospitalQueueSystem.Data;
using HospitalQueueSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Services;

/// <summary>Doctor -> (Finance, if paying) -> Laboratory -> back to the same doctor.</summary>
public class LabService
{
    private readonly ApplicationDbContext _db;
    private readonly CodeGenerator _codes;

    public LabService(ApplicationDbContext db, CodeGenerator codes)
    {
        _db = db;
        _codes = codes;
    }

    public async Task<Dictionary<string, decimal>> GetActiveCatalogAsync()
    {
        var dbTests = await _db.LabTests.Where(t => t.IsActive).OrderBy(t => t.NameEn).ToListAsync();
        if (dbTests.Count > 0)
            return dbTests.ToDictionary(t => t.NameEn, t => t.Price);
        return LabCatalog.Tests.ToDictionary(kv => kv.Key, kv => kv.Value);
    }

    public async Task<(bool Success, string MessageKey)> OrderAsync(int ticketId, int doctorId, string testName, string? note, string actor)
    {
        var ticket = await _db.QueueTickets
            .Include(q => q.Patient)
            .FirstOrDefaultAsync(q => q.Id == ticketId && q.DoctorId == doctorId);

        var catalog = await GetActiveCatalogAsync();
        if (ticket == null || !catalog.TryGetValue(testName ?? string.Empty, out var price) ||
            ticket.Status is not (QueueStatus.Called or QueueStatus.InConsultation or QueueStatus.AtLaboratory))
            return (false, "InvalidInputError");

        if (ticket.RequiresPaymentBeforeTreatment)
            return (false, "PaymentRequiredBeforeTreatment");

        var paying = ticket.CoverageType == CoverageType.WithPayment || !ticket.IsInsuranceVerifiedByStaff;
        var code = await _codes.NextLabOrderCodeAsync();

        var labTestMeta = await _db.LabTests.FirstOrDefaultAsync(t => t.NameEn == testName);

        _db.LabOrders.Add(new LabOrder
        {
            OrderCode = code,
            QueueTicketId = ticket.Id,
            PatientId = ticket.PatientId,
            DoctorId = doctorId,
            TestName = testName!,
            ClinicalNote = note?.Trim(),
            ReferenceRange = labTestMeta?.DefaultReferenceRange,
            Status = paying ? LabOrderStatus.AwaitingPayment : LabOrderStatus.Pending
        });

        if (paying)
        {
            _db.BillingInvoices.Add(new BillingInvoice
            {
                InvoiceNumber = await _codes.NextInvoiceNumberAsync(),
                PatientId = ticket.PatientId,
                Category = InvoiceCategory.Laboratory,
                Description = $"Lab: {testName} ({code})",
                Amount = price,
                RelatedReferenceCode = code,
                CreatedBy = actor
            });
        }

        ticket.Status = QueueStatus.AtLaboratory;
        ticket.ConcurrencyToken = Guid.NewGuid();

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

    public async Task<bool> SubmitResultAsync(
        int orderId, string result, string actor,
        string? referenceRange = null, bool isAbnormal = false, string? attachmentPath = null)
    {
        var order = await _db.LabOrders.FirstOrDefaultAsync(o => o.Id == orderId);
        if (order == null || order.Status != LabOrderStatus.Pending || string.IsNullOrWhiteSpace(result))
            return false;

        order.Status = LabOrderStatus.Completed;
        order.Result = result.Trim();
        if (!string.IsNullOrWhiteSpace(referenceRange))
            order.ReferenceRange = referenceRange.Trim();
        order.IsAbnormal = isAbnormal;
        if (!string.IsNullOrWhiteSpace(attachmentPath))
            order.AttachmentPath = attachmentPath;
        order.CompletedAt = DateTime.UtcNow;
        order.CompletedBy = actor;
        await _db.SaveChangesAsync();

        await ReturnToDoctorIfDoneAsync(order, actor, isAbnormal);
        return true;
    }

    public async Task<bool> RejectSpecimenAsync(int orderId, string reason, string actor)
    {
        var order = await _db.LabOrders.FirstOrDefaultAsync(o => o.Id == orderId);
        if (order == null || order.Status != LabOrderStatus.Pending || string.IsNullOrWhiteSpace(reason))
            return false;

        order.Status = LabOrderStatus.Rejected;
        order.SpecimenRejectedReason = reason.Trim();
        order.CompletedAt = DateTime.UtcNow;
        order.CompletedBy = actor;
        await _db.SaveChangesAsync();

        await ReturnToDoctorIfDoneAsync(order, actor, true);
        return true;
    }

    public async Task CancelAsync(string orderCode, string actor)
    {
        var order = await _db.LabOrders.FirstOrDefaultAsync(o => o.OrderCode == orderCode);
        if (order == null || order.Status is not (LabOrderStatus.AwaitingPayment or LabOrderStatus.Pending))
            return;

        order.Status = LabOrderStatus.Cancelled;
        await _db.SaveChangesAsync();
        await ReturnToDoctorIfDoneAsync(order, actor, false);
    }

    private async Task ReturnToDoctorIfDoneAsync(LabOrder order, string actor, bool abnormalAlert)
    {
        var open = await _db.LabOrders.AnyAsync(o => o.QueueTicketId == order.QueueTicketId &&
            (o.Status == LabOrderStatus.AwaitingPayment || o.Status == LabOrderStatus.Pending));
        if (open)
            return;

        var ticket = await _db.QueueTickets.FirstOrDefaultAsync(q => q.Id == order.QueueTicketId);
        if (ticket == null || ticket.Status != QueueStatus.AtLaboratory)
            return;

        ticket.Status = QueueStatus.Waiting;
        ticket.ConcurrencyToken = Guid.NewGuid();
        var doctorUser = await _db.AppUsers.FirstOrDefaultAsync(u => u.Role == UserRole.Doctor && u.DoctorId == ticket.DoctorId);
        var alertPrefixEn = abnormalAlert ? "⚠️ ATTENTION: " : "";
        var alertPrefixAm = abnormalAlert ? "⚠️ ትኩረት: " : "";

        Notify(UserRole.Doctor, actor,
            $"{alertPrefixEn}Patient back from laboratory: {ticket.TicketNumber}",
            $"{alertPrefixAm}ታካሚው ከላብ ተመልሷል: {ticket.TicketNumber}",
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
