using System.Security.Cryptography;
using HospitalQueueSystem.Data;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Services;

/// <summary>
/// Generates collision-resistant unique reference codes and daily resetting queue ticket numbers.
/// </summary>
public class CodeGenerator
{
    private readonly ApplicationDbContext _db;

    public CodeGenerator(ApplicationDbContext db) => _db = db;

    public async Task<string> NextMrnAsync() =>
        await GenerateUniqueAsync("MRN", async code => await _db.Patients.AnyAsync(p => p.MedicalRecordNumber == code));

    public async Task<string> NextAppointmentCodeAsync() =>
        await GenerateUniqueAsync("APT", async code => await _db.Appointments.AnyAsync(a => a.ReferenceCode == code));

    public async Task<string> NextPrescriptionCodeAsync() =>
        await GenerateUniqueAsync("RX", async code => await _db.Prescriptions.AnyAsync(p => p.PrescriptionCode == code));

    public async Task<string> NextInvoiceNumberAsync() =>
        await GenerateUniqueAsync("INV", async code => await _db.BillingInvoices.AnyAsync(b => b.InvoiceNumber == code));

    public async Task<string> NextLabOrderCodeAsync() =>
        await GenerateUniqueAsync("LAB", async code => await _db.LabOrders.AnyAsync(l => l.OrderCode == code));

    public async Task<string> NextReferralCodeAsync() =>
        await GenerateUniqueAsync("REF", async code => await _db.Referrals.AnyAsync(r => r.ReferenceCode == code));

    /// <summary>Daily resetting queue ticket number: e.g. MED-20270101-001 (short display: MED-001).</summary>
    public async Task<string> NextDailyTicketNumberAsync(int departmentId, string deptCode, DateOnly visitDate)
    {
        var dayStamp = visitDate.ToString("yyMMdd");
        var code = deptCode.Trim().ToUpperInvariant();
        var seq = await _db.QueueTickets.CountAsync(q => q.DepartmentId == departmentId && q.VisitDate == visitDate) + 1;

        while (true)
        {
            var candidate = $"{code}-{dayStamp}-{seq:D3}";
            if (!await _db.QueueTickets.AnyAsync(q => q.TicketNumber == candidate))
                return candidate;
            seq++;
        }
    }

    private static async Task<string> GenerateUniqueAsync(string prefix, Func<string, Task<bool>> existsAsync)
    {
        var stamp = HospitalClock.LocalNow.ToString("yyMMdd");
        for (var i = 0; i < 20; i++)
        {
            var rand = RandomNumberGenerator.GetInt32(1000, 999999);
            var candidate = $"{prefix}-{stamp}-{rand}";
            if (!await existsAsync(candidate))
                return candidate;
        }
        return $"{prefix}-{Guid.NewGuid():N}"[..20].ToUpperInvariant();
    }
}
