using System.Text;
using HospitalQueueSystem.Data;
using HospitalQueueSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Services;

public class ReportBuildResult
{
    public string ContentCsv { get; set; } = string.Empty;
    public string SummaryText { get; set; } = string.Empty;
    public List<DoctorReportSlice> DoctorSlices { get; set; } = new();
}

public class DoctorReportSlice
{
    public int DoctorId { get; set; }
    public string DoctorNameEn { get; set; } = string.Empty;
    public string DoctorNameAm { get; set; } = string.Empty;
    public string SummaryText { get; set; } = string.Empty;
    public string ContentCsv { get; set; } = string.Empty;
}

public class ReportGenerator
{
    private readonly ApplicationDbContext _db;

    public ReportGenerator(ApplicationDbContext db)
    {
        _db = db;
    }

    public async Task<ReportBuildResult> BuildAsync(SystemReport report, CancellationToken ct = default)
    {
        var fromDt = report.DateFrom.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var toDt = report.DateTo.ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc);
        var csv = new StringBuilder();
        var result = new ReportBuildResult();

        switch (report.ReportType)
        {
            case "DoctorPerformance":
            case "DoctorUtilization":
            {
                var doctors = await _db.Doctors
                    .Include(d => d.Department)
                    .OrderBy(d => d.FullNameEn)
                    .ToListAsync(ct);

                var appointments = await _db.Appointments
                    .Where(a => a.AppointmentDate >= report.DateFrom && a.AppointmentDate <= report.DateTo)
                    .ToListAsync(ct);

                var tickets = await _db.QueueTickets
                    .Where(q => q.JoinedAt >= fromDt && q.JoinedAt <= toDt)
                    .ToListAsync(ct);

                var referrals = await _db.Referrals
                    .Where(r => r.CreatedAt >= fromDt && r.CreatedAt <= toDt)
                    .ToListAsync(ct);

                csv.AppendLine("DoctorId,Doctor,Specialty,Department,Status,TotalAppointments,CompletedVisits,NoShows,NoShowRatePercent,AvgWaitMinutes,ReferralsCreated");

                int totalVisits = 0;
                int totalNoShows = 0;

                foreach (var d in doctors)
                {
                    var docAppts = appointments.Where(a => a.DoctorId == d.Id).ToList();
                    var docTickets = tickets.Where(q => q.DoctorId == d.Id).ToList();
                    var docReferrals = referrals.Count(r => r.FromDoctorId == d.Id);

                    var completed = docTickets.Count(q => q.Status == QueueStatus.Completed);
                    var noShows = docTickets.Count(q => q.Status == QueueStatus.NoShow) +
                                  docAppts.Count(a => a.Status == AppointmentStatus.NoShow && a.QueueTicket == null);
                    var totalApptCount = docAppts.Count;
                    var denom = Math.Max(1, docTickets.Count + docAppts.Count(a => a.Status == AppointmentStatus.NoShow));
                    var noShowPct = Math.Round((double)noShows / denom * 100.0, 1);

                    var called = docTickets.Where(q => q.CalledAt.HasValue).ToList();
                    var avgWait = called.Count > 0
                        ? Math.Round(called.Average(q => Math.Max(0, (q.CalledAt!.Value - q.JoinedAt).TotalMinutes)), 1)
                        : 0.0;

                    totalVisits += completed;
                    totalNoShows += noShows;

                    var docStatus = !d.IsActive ? "Deactivated" : d.IsOnLeave ? "OnLeave" : "Active";
                    var row = $"{d.Id},\"{Escape(d.FullNameEn)}\",\"{Escape(d.SpecialtyEn)}\",\"{Escape(d.Department?.NameEn)}\",\"{docStatus}\",{totalApptCount},{completed},{noShows},{noShowPct},{avgWait},{docReferrals}";
                    csv.AppendLine(row);

                    // Personal slice for this doctor ONLY (self-evaluation)
                    var sliceCsv = new StringBuilder();
                    sliceCsv.AppendLine("DoctorId,Doctor,Specialty,Department,Status,TotalAppointments,CompletedVisits,NoShows,NoShowRatePercent,AvgWaitMinutes,ReferralsCreated");
                    sliceCsv.AppendLine(row);

                    result.DoctorSlices.Add(new DoctorReportSlice
                    {
                        DoctorId = d.Id,
                        DoctorNameEn = d.FullNameEn,
                        DoctorNameAm = d.FullNameAm,
                        SummaryText = $"{d.FullNameEn}: Appointments={totalApptCount}, Completed={completed}, NoShow={noShows} ({noShowPct}%), AvgWait={avgWait} min, Referrals={docReferrals}",
                        ContentCsv = sliceCsv.ToString()
                    });
                }

                result.SummaryText = $"Doctors Evaluated: {doctors.Count} | Completed Visits: {totalVisits} | No-Shows: {totalNoShows} ({report.DateFrom:yyyy-MM-dd} to {report.DateTo:yyyy-MM-dd})";
                break;
            }

            case "NoShowRate":
            {
                var doctors = await _db.Doctors.Include(d => d.Department).ToListAsync(ct);
                var appts = await _db.Appointments
                    .Where(a => a.AppointmentDate >= report.DateFrom && a.AppointmentDate <= report.DateTo)
                    .ToListAsync(ct);
                var tickets = await _db.QueueTickets
                    .Where(q => q.JoinedAt >= fromDt && q.JoinedAt <= toDt)
                    .ToListAsync(ct);

                csv.AppendLine("Doctor,Department,TotalScheduled,CheckedInOrWalkIn,NoShowCount,NoShowRatePercent");
                int grandTotal = 0;
                int grandNoShow = 0;

                foreach (var d in doctors)
                {
                    var docAppts = appts.Where(a => a.DoctorId == d.Id).ToList();
                    var docTickets = tickets.Where(q => q.DoctorId == d.Id).ToList();
                    var noShows = docAppts.Count(a => a.Status == AppointmentStatus.NoShow) +
                                  docTickets.Count(q => q.IsWalkIn && q.Status == QueueStatus.NoShow);
                    var total = docAppts.Count + docTickets.Count(q => q.IsWalkIn);
                    var pct = total > 0 ? Math.Round((double)noShows / total * 100.0, 1) : 0.0;

                    grandTotal += total;
                    grandNoShow += noShows;

                    csv.AppendLine($"\"{Escape(d.FullNameEn)}\",\"{Escape(d.Department?.NameEn)}\",{docAppts.Count},{docTickets.Count},{noShows},{pct}");
                }

                var overallPct = grandTotal > 0 ? Math.Round((double)grandNoShow / grandTotal * 100.0, 1) : 0.0;
                result.SummaryText = $"Overall No-Show Rate: {overallPct}% ({grandNoShow} / {grandTotal} visits) from {report.DateFrom:yyyy-MM-dd} to {report.DateTo:yyyy-MM-dd}";
                break;
            }

            case "AverageWaitingTime":
            case "QueuePerformance":
            {
                var tickets = await _db.QueueTickets
                    .Include(q => q.Doctor)
                    .Include(q => q.Department)
                    .Where(q => q.JoinedAt >= fromDt && q.JoinedAt <= toDt)
                    .OrderByDescending(q => q.JoinedAt)
                    .ToListAsync(ct);

                csv.AppendLine("Doctor,Department,TotalTickets,CalledTickets,AverageWaitMinutes,MaxWaitMinutes");
                var byDoc = tickets.GroupBy(t => new { t.DoctorId, DocName = t.Doctor?.FullNameEn ?? "Unknown", DeptName = t.Department?.NameEn ?? "Unknown" });
                var allWaits = new List<double>();

                foreach (var grp in byDoc)
                {
                    var waits = grp.Where(t => t.CalledAt.HasValue)
                        .Select(t => Math.Max(0, (t.CalledAt!.Value - t.JoinedAt).TotalMinutes))
                        .ToList();
                    allWaits.AddRange(waits);

                    var avg = waits.Count > 0 ? Math.Round(waits.Average(), 1) : 0.0;
                    var max = waits.Count > 0 ? Math.Round(waits.Max(), 1) : 0.0;
                    csv.AppendLine($"\"{Escape(grp.Key.DocName)}\",\"{Escape(grp.Key.DeptName)}\",{grp.Count()},{waits.Count},{avg},{max}");
                }

                var overallAvg = allWaits.Count > 0 ? Math.Round(allWaits.Average(), 1) : 0.0;
                result.SummaryText = $"Hospital Avg Wait Time: {overallAvg} min across {allWaits.Count} called tickets (Total Tickets: {tickets.Count})";
                break;
            }

            case "FinanceReport":
            {
                var invoices = await _db.BillingInvoices
                    .Include(b => b.Patient)
                    .Where(b => b.CreatedAt >= fromDt && b.CreatedAt <= toDt)
                    .OrderByDescending(b => b.CreatedAt)
                    .ToListAsync(ct);

                csv.AppendLine("InvoiceNumber,Patient,Category,Description,AmountETB,Status,PaymentMethod,CreatedAt,PaidAt");
                foreach (var inv in invoices)
                {
                    csv.AppendLine($"\"{Escape(inv.InvoiceNumber)}\",\"{Escape(inv.Patient?.FullName)}\",\"{inv.Category}\",\"{Escape(inv.Description)}\",{inv.Amount:0.00},\"{inv.Status}\",\"{inv.PaymentMethod?.ToString() ?? "-"}\",\"{inv.CreatedAt:O}\",\"{inv.PaidAt:O}\"");
                }

                var paidTotal = invoices.Where(i => i.Status == InvoiceStatus.Paid).Sum(i => i.Amount);
                var pendingTotal = invoices.Where(i => i.Status == InvoiceStatus.Pending).Sum(i => i.Amount);
                result.SummaryText = $"Finance ({report.DateFrom:yyyy-MM-dd} to {report.DateTo:yyyy-MM-dd}): Collected={paidTotal:0.00} ETB | Pending={pendingTotal:0.00} ETB | Invoices={invoices.Count}";
                break;
            }

            case "PharmacyReport":
            {
                var prescriptions = await _db.Prescriptions
                    .Include(p => p.Patient)
                    .Include(p => p.Doctor)
                    .Include(p => p.Medication)
                    .Where(p => p.CreatedAt >= fromDt && p.CreatedAt <= toDt)
                    .OrderByDescending(p => p.CreatedAt)
                    .ToListAsync(ct);

                csv.AppendLine("PrescriptionCode,Patient,Doctor,Medication,Quantity,Status,CreatedAt,DispensedAt");
                foreach (var rx in prescriptions)
                {
                    csv.AppendLine($"\"{Escape(rx.PrescriptionCode)}\",\"{Escape(rx.Patient?.FullName)}\",\"{Escape(rx.Doctor?.FullNameEn)}\",\"{Escape(rx.Medication?.NameEn)}\",{rx.Quantity},\"{rx.Status}\",\"{rx.CreatedAt:O}\",\"{rx.DispensedAt:O}\"");
                }

                var dispensed = prescriptions.Count(p => p.Status == PrescriptionStatus.Dispensed);
                var lowStock = await _db.Medications.CountAsync(m => m.IsActive && m.StockQuantity <= m.ReorderLevel, ct);
                result.SummaryText = $"Pharmacy ({report.DateFrom:yyyy-MM-dd} to {report.DateTo:yyyy-MM-dd}): Prescriptions={prescriptions.Count} | Dispensed={dispensed} | LowStockItems={lowStock}";
                break;
            }

            default: // Appointments / AppointmentsSummary
            {
                var appts = await _db.Appointments
                    .Include(a => a.Patient)
                    .Include(a => a.Doctor)
                    .Include(a => a.Department)
                    .Where(a => a.AppointmentDate >= report.DateFrom && a.AppointmentDate <= report.DateTo)
                    .OrderBy(a => a.AppointmentDate)
                    .ThenBy(a => a.TimeSlot)
                    .ToListAsync(ct);

                csv.AppendLine("ReferenceCode,Patient,Department,Doctor,Date,TimeSlot,Status");
                foreach (var a in appts)
                {
                    csv.AppendLine($"\"{Escape(a.ReferenceCode)}\",\"{Escape(a.Patient?.FullName)}\",\"{Escape(a.Department?.NameEn)}\",\"{Escape(a.Doctor?.FullNameEn)}\",\"{a.AppointmentDate:yyyy-MM-dd}\",\"{a.TimeSlot}\",\"{a.Status}\"");
                }

                var completed = appts.Count(a => a.Status == AppointmentStatus.Completed);
                var cancelled = appts.Count(a => a.Status == AppointmentStatus.Cancelled);
                var noShow = appts.Count(a => a.Status == AppointmentStatus.NoShow);
                result.SummaryText = $"Appointments ({report.DateFrom:yyyy-MM-dd} to {report.DateTo:yyyy-MM-dd}): Total={appts.Count}, Completed={completed}, Cancelled={cancelled}, NoShow={noShow}";
                break;
            }
        }

        result.ContentCsv = csv.ToString();
        return result;
    }

    private static string Escape(string? val) => (val ?? string.Empty).Replace("\"", "\"\"");
}
