using HospitalQueueSystem.Data;
using HospitalQueueSystem.Hubs;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Events;

/// <summary>
/// Loose-coupled subscriber that handles doctor lifecycle, report distribution,
/// and referral workflow side-effects without producers knowing about consumers.
/// </summary>
public class DomainEventSubscribers
{
    private readonly ApplicationDbContext _db;
    private readonly IHubContext<QueueHub> _hub;
    private readonly ILogger<DomainEventSubscribers> _logger;

    public DomainEventSubscribers(
        ApplicationDbContext db,
        IHubContext<QueueHub> hub,
        ILogger<DomainEventSubscribers> logger)
    {
        _db = db;
        _hub = hub;
        _logger = logger;
    }

    public async Task OnDoctorLifecycleChangedAsync(object? sender, DoctorLifecycleEventArgs e)
    {
        _db.EventLogs.Add(new EventLog
        {
            EventType = e.EventName,
            EntityName = nameof(Doctor),
            EntityId = e.DoctorId,
            DescriptionEn = e.DetailsEn,
            DescriptionAm = e.DetailsAm,
            TriggeredBy = e.TriggeredBy,
            OccurredAt = e.OccurredAt
        });
        await _db.SaveChangesAsync();

        _logger.LogInformation("Domain Event {EventName}: Doctor #{DoctorId}", e.EventName, e.DoctorId);

        await _hub.Clients.Groups("role-OperationsAdmin", "role-SuperAdmin", "role-Receptionist", "role-Doctor").SendAsync("ReceiveQueueUpdate", new
        {
            eventType = e.EventName,
            doctorId = e.DoctorId,
            messageEn = e.DetailsEn,
            messageAm = e.DetailsAm,
            occurredAt = e.OccurredAt
        });
    }

    public async Task OnReportRequestedAsync(object? sender, ReportEventArgs e)
    {
        _db.EventLogs.Add(new EventLog
        {
            EventType = "reportRequested",
            EntityName = nameof(SystemReport),
            EntityId = e.ReportId,
            DescriptionEn = $"Report requested ({e.ReportType}): {e.TitleEn} [{e.DateFrom:yyyy-MM-dd} to {e.DateTo:yyyy-MM-dd}].",
            DescriptionAm = $"ሪፖርት ተጠይቋል ({e.ReportType}): {e.TitleAm} [{e.DateFrom:yyyy-MM-dd} - {e.DateTo:yyyy-MM-dd}]።",
            TriggeredBy = e.TriggeredBy,
            OccurredAt = e.OccurredAt
        });
        await _db.SaveChangesAsync();

        await _hub.Clients.Groups("role-SupportAdmin", "role-SuperAdmin").SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "reportRequested",
            reportId = e.ReportId,
            messageEn = $"Report requested: {e.TitleEn}",
            messageAm = $"ሪፖርት ተጠይቋል: {e.TitleAm}",
            occurredAt = e.OccurredAt
        });
    }

    public async Task OnReportGeneratedAsync(object? sender, ReportGeneratedNotificationArgs args)
    {
        var e = args.Event;
        var build = args.BuildResult;

        _db.EventLogs.Add(new EventLog
        {
            EventType = "reportGenerated",
            EntityName = nameof(SystemReport),
            EntityId = e.ReportId,
            DescriptionEn = $"Report #{e.ReportId} ({e.TitleEn}) generated: {e.SummaryText}",
            DescriptionAm = $"ሪፖርት #{e.ReportId} ({e.TitleAm}) ተዘጋጅቷል። {e.SummaryText}",
            TriggeredBy = e.TriggeredBy,
            OccurredAt = e.OccurredAt
        });

        // 1. Super Admin receives a copy of ALL reports (monitoring, audit & executive summary)
        _db.ReportDeliveries.Add(new ReportDelivery
        {
            SystemReportId = e.ReportId,
            RecipientRole = UserRole.SuperAdmin,
            TitleEn = e.TitleEn,
            TitleAm = e.TitleAm,
            SummaryText = e.SummaryText,
            ContentCsv = build.ContentCsv,
            DeliveredAt = e.OccurredAt
        });
        _db.Notifications.Add(new NotificationRecord
        {
            TitleEn = $"Audit & Executive Report: {e.TitleEn}",
            TitleAm = $"የኦዲት እና ማጠቃለያ ሪፖርት: {e.TitleAm}",
            MessageEn = e.SummaryText ?? e.TitleEn,
            MessageAm = e.SummaryText ?? e.TitleAm,
            IsBroadcast = false,
            TargetRole = UserRole.SuperAdmin,
            Channel = "Event:reportGenerated",
            SentBy = e.TriggeredBy,
            SentAt = e.OccurredAt
        });

        // 2. Operations Admin receives DoctorPerformance + Appointments reports (operational decisions)
        if (e.ReportType is "DoctorPerformance" or "DoctorUtilization" or "Appointments" or "AppointmentsSummary")
        {
            _db.ReportDeliveries.Add(new ReportDelivery
            {
                SystemReportId = e.ReportId,
                RecipientRole = UserRole.OperationsAdmin,
                TitleEn = e.TitleEn,
                TitleAm = e.TitleAm,
                SummaryText = e.SummaryText,
                ContentCsv = build.ContentCsv,
                DeliveredAt = e.OccurredAt
            });
            _db.Notifications.Add(new NotificationRecord
            {
                TitleEn = $"Operational Report: {e.TitleEn}",
                TitleAm = $"የስራ ውሳኔ ሪፖርት: {e.TitleAm}",
                MessageEn = e.SummaryText ?? e.TitleEn,
                MessageAm = e.SummaryText ?? e.TitleAm,
                IsBroadcast = false,
                TargetRole = UserRole.OperationsAdmin,
                Channel = "Event:reportGenerated",
                SentBy = e.TriggeredBy,
                SentAt = e.OccurredAt
            });
        }

        // 4. Doctor receives ONLY their own performance report (self-evaluation)
        if (build.DoctorSlices.Count > 0)
        {
            var doctorUsers = await _db.AppUsers
                .Where(u => u.Role == UserRole.Doctor && u.DoctorId != null)
                .ToListAsync();

            foreach (var slice in build.DoctorSlices)
            {
                _db.ReportDeliveries.Add(new ReportDelivery
                {
                    SystemReportId = e.ReportId,
                    RecipientRole = UserRole.Doctor,
                    RecipientDoctorId = slice.DoctorId,
                    TitleEn = $"My Performance Report ({e.DateFrom:yyyy-MM-dd} to {e.DateTo:yyyy-MM-dd})",
                    TitleAm = $"የራሴ የአፈጻጸም ሪፖርት ({e.DateFrom:yyyy-MM-dd} - {e.DateTo:yyyy-MM-dd})",
                    SummaryText = slice.SummaryText,
                    ContentCsv = slice.ContentCsv,
                    DeliveredAt = e.OccurredAt
                });

                var docUser = doctorUsers.FirstOrDefault(u => u.DoctorId == slice.DoctorId);
                if (docUser != null)
                {
                    _db.Notifications.Add(new NotificationRecord
                    {
                        TitleEn = "Your Doctor Performance Report is Ready",
                        TitleAm = "የራስዎ የሐኪም አፈጻጸም ሪፖርት ዝግጁ ነው",
                        MessageEn = slice.SummaryText,
                        MessageAm = slice.SummaryText,
                        IsBroadcast = false,
                        TargetRole = UserRole.Doctor,
                        TargetUserId = docUser.Id,
                        TargetUserEmail = docUser.Email,
                        Channel = "Event:reportGenerated",
                        SentBy = e.TriggeredBy,
                        SentAt = e.OccurredAt
                    });
                }
            }
        }

        await _db.SaveChangesAsync();

        await _hub.Clients.Groups("role-SupportAdmin", "role-SuperAdmin", "role-OperationsAdmin", "role-Doctor").SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "reportGenerated",
            reportId = e.ReportId,
            messageEn = $"Report generated: {e.TitleEn}",
            messageAm = $"ሪፖርት ተዘጋጅቷል: {e.TitleAm}",
            occurredAt = e.OccurredAt
        });
    }

    public async Task OnReferralCreatedAsync(object? sender, ReferralEventArgs e)
    {
        var targetLabel = !string.IsNullOrWhiteSpace(e.ToDoctorNameEn)
            ? e.ToDoctorNameEn
            : (e.TargetFacilityOrSpecialty ?? e.ReferralType.ToString());

        // 1. Super Admin audit_log
        _db.EventLogs.Add(new EventLog
        {
            EventType = "referralCreated",
            EntityName = nameof(Referral),
            EntityId = e.ReferralId,
            DescriptionEn = $"Referral {e.ReferenceCode} ({e.ReferralType}) created by {e.FromDoctorNameEn} for {e.PatientName} -> {targetLabel}.",
            DescriptionAm = $"ሪፈራል {e.ReferenceCode} ({e.ReferralType}) በ{e.FromDoctorNameAm} ለ{e.PatientName} ወደ {targetLabel} ተፈጥሯል።",
            TriggeredBy = e.TriggeredBy,
            OccurredAt = e.OccurredAt
        });

        // 2. Operations Admin notification (pending approval)
        _db.Notifications.Add(new NotificationRecord
        {
            TitleEn = $"New Referral Pending Approval: {e.ReferenceCode}",
            TitleAm = $"ማጽደቅ የሚጠብቅ አዲስ ሪፈራል: {e.ReferenceCode}",
            MessageEn = $"{e.FromDoctorNameEn} referred {e.PatientName} ({e.ReferralType}) -> {targetLabel}. Reason: {e.Reason}",
            MessageAm = $"{e.FromDoctorNameAm} ታካሚ {e.PatientName}ን ወደ {targetLabel} መርተዋል። ምክንያት: {e.Reason}",
            IsBroadcast = false,
            TargetRole = UserRole.OperationsAdmin,
            Channel = "Event:referralCreated",
            SentBy = e.TriggeredBy,
            SentAt = e.OccurredAt
        });

        // 3. Target Doctor notification (if internal / specialist doctor)
        if (e.ToDoctorId.HasValue)
        {
            var targetDocUser = await _db.AppUsers
                .FirstOrDefaultAsync(u => u.Role == UserRole.Doctor && u.DoctorId == e.ToDoctorId.Value);
            _db.Notifications.Add(new NotificationRecord
            {
                TitleEn = $"Incoming Patient Referral: {e.ReferenceCode}",
                TitleAm = $"ወደ እርስዎ የተላከ ሪፈራል: {e.ReferenceCode}",
                MessageEn = $"{e.FromDoctorNameEn} referred patient {e.PatientName} to you. Reason: {e.Reason}",
                MessageAm = $"{e.FromDoctorNameAm} ታካሚ {e.PatientName}ን ወደ እርስዎ መርተዋል። ምክንያት: {e.Reason}",
                IsBroadcast = false,
                TargetRole = UserRole.Doctor,
                TargetUserId = targetDocUser?.Id,
                TargetUserEmail = targetDocUser?.Email,
                Channel = "Event:referralCreated",
                SentBy = e.TriggeredBy,
                SentAt = e.OccurredAt
            });
        }

        // 4. Support Admin notifies patient (SMS/Email)
        var patientUser = await _db.AppUsers
            .FirstOrDefaultAsync(u => u.Role == UserRole.Patient && u.PatientId == e.PatientId);
        _db.Notifications.Add(new NotificationRecord
        {
            TitleEn = $"Referral Notice ({e.ReferenceCode})",
            TitleAm = $"የሪፈራል ማሳወቂያ ({e.ReferenceCode})",
            MessageEn = $"Dear {e.PatientName}, your doctor ({e.FromDoctorNameEn}) created a referral to {targetLabel}. Pending Operations approval.",
            MessageAm = $"ውድ {e.PatientName}፣ ሐኪምዎ ({e.FromDoctorNameAm}) ወደ {targetLabel} ሪፈራል ፈጥረዋል። የኦፕሬሽን ማጽደቅን በመጠበቅ ላይ ነው።",
            IsBroadcast = false,
            TargetRole = UserRole.Patient,
            TargetUserId = patientUser?.Id,
            TargetUserEmail = patientUser?.Email ?? e.PatientEmail ?? e.PatientPhone,
            Channel = "SMS/Email (SupportAdmin)",
            SentBy = "SupportAdmin (Auto-Event)",
            SentAt = e.OccurredAt
        });

        await _db.SaveChangesAsync();

        await _hub.Clients.Groups("role-OperationsAdmin", "role-Doctor", "role-SuperAdmin").SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "referralCreated",
            referenceCode = e.ReferenceCode,
            messageEn = $"Referral {e.ReferenceCode} created -> {targetLabel}",
            messageAm = $"ሪፈራል {e.ReferenceCode} ተፈጥሯል -> {targetLabel}",
            occurredAt = e.OccurredAt
        });
    }

    public async Task OnReferralReviewedAsync(object? sender, ReferralEventArgs e)
    {
        var isApproved = e.EventName == "referralApproved";
        var targetLabel = !string.IsNullOrWhiteSpace(e.ToDoctorNameEn)
            ? e.ToDoctorNameEn
            : (e.TargetFacilityOrSpecialty ?? e.ReferralType.ToString());

        // 1. Super Admin audit_log
        _db.EventLogs.Add(new EventLog
        {
            EventType = e.EventName,
            EntityName = nameof(Referral),
            EntityId = e.ReferralId,
            DescriptionEn = $"Referral {e.ReferenceCode} for {e.PatientName} ({targetLabel}) was {(isApproved ? "APPROVED" : "CANCELLED")} by {e.TriggeredBy}.",
            DescriptionAm = $"ሪፈራል {e.ReferenceCode} ለ{e.PatientName} ({targetLabel}) በ{e.TriggeredBy} {(isApproved ? "ጸድቋል" : "ተሰርዟል")}።",
            TriggeredBy = e.TriggeredBy,
            OccurredAt = e.OccurredAt
        });

        // 2. Notify Creating Doctor
        var fromDocUser = await _db.AppUsers
            .FirstOrDefaultAsync(u => u.Role == UserRole.Doctor && u.DoctorId == e.FromDoctorId);
        _db.Notifications.Add(new NotificationRecord
        {
            TitleEn = $"Referral {e.ReferenceCode} {(isApproved ? "Approved" : "Cancelled")}",
            TitleAm = $"ሪፈራል {e.ReferenceCode} {(isApproved ? "ጸድቋል" : "ተሰርዟል")}",
            MessageEn = $"Your referral {e.ReferenceCode} for {e.PatientName} was {(isApproved ? "approved" : "cancelled")} by Operations Admin.",
            MessageAm = $"ለ{e.PatientName} የፈጠሩት ሪፈራል {e.ReferenceCode} በኦፕሬሽን አድሚን {(isApproved ? "ጸድቋል" : "ተሰርዟል")}።",
            IsBroadcast = false,
            TargetRole = UserRole.Doctor,
            TargetUserId = fromDocUser?.Id,
            TargetUserEmail = fromDocUser?.Email,
            Channel = $"Event:{e.EventName}",
            SentBy = e.TriggeredBy,
            SentAt = e.OccurredAt
        });

        // 3. Support Admin notifies Patient (SMS/Email)
        var patientUser = await _db.AppUsers
            .FirstOrDefaultAsync(u => u.Role == UserRole.Patient && u.PatientId == e.PatientId);
        _db.Notifications.Add(new NotificationRecord
        {
            TitleEn = $"Referral {e.ReferenceCode} Update",
            TitleAm = $"የሪፈራል {e.ReferenceCode} ሁኔታ",
            MessageEn = isApproved
                ? $"Dear {e.PatientName}, your referral {e.ReferenceCode} to {targetLabel} is APPROVED."
                : $"Dear {e.PatientName}, your referral {e.ReferenceCode} to {targetLabel} was cancelled.",
            MessageAm = isApproved
                ? $"ውድ {e.PatientName}፣ ወደ {targetLabel} የተላከው ሪፈራልዎ {e.ReferenceCode} ጸድቋል።"
                : $"ውድ {e.PatientName}፣ ሪፈራልዎ {e.ReferenceCode} ተሰርዟል።",
            IsBroadcast = false,
            TargetRole = UserRole.Patient,
            TargetUserId = patientUser?.Id,
            TargetUserEmail = patientUser?.Email ?? e.PatientEmail ?? e.PatientPhone,
            Channel = "SMS/Email (SupportAdmin)",
            SentBy = "SupportAdmin (Auto-Event)",
            SentAt = e.OccurredAt
        });

        await _db.SaveChangesAsync();

        await _hub.Clients.Groups("role-OperationsAdmin", "role-Doctor", "role-SuperAdmin").SendAsync("ReceiveQueueUpdate", new
        {
            eventType = e.EventName,
            referenceCode = e.ReferenceCode,
            messageEn = $"Referral {e.ReferenceCode} {(isApproved ? "approved" : "cancelled")}",
            messageAm = $"ሪፈራል {e.ReferenceCode} {(isApproved ? "ጸድቋል" : "ተሰርዟል")}",
            occurredAt = e.OccurredAt
        });
    }

    public async Task OnPrescriptionCreatedAsync(object? sender, PrescriptionEventArgs e)
    {
        // 1. Audit Log
        _db.EventLogs.Add(new EventLog
        {
            EventType = "prescriptionCreated",
            EntityName = nameof(Prescription),
            EntityId = e.PrescriptionId,
            DescriptionEn = $"Prescription {e.PrescriptionCode} issued by {e.DoctorNameEn} for {e.PatientName}: {e.MedicationNameEn} x{e.Quantity}.",
            DescriptionAm = $"የመድኃኒት ማዘዣ {e.PrescriptionCode} በ{e.DoctorNameAm} ለ{e.PatientName} ተጽፏል: {e.MedicationNameAm} x{e.Quantity}።",
            TriggeredBy = e.TriggeredBy,
            OccurredAt = e.OccurredAt
        });

        // 2. Auto-generate Pharmacy Billing Invoice for Finance (loose-coupled event reaction)
        BillingInvoice? invoice = null;
        if (!e.CoveredFree)
        {
        var invCode = $"INV-{HospitalClock.LocalNow:yyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
        invoice = new BillingInvoice
        {
            InvoiceNumber = invCode,
            PatientId = e.PatientId,
            Category = InvoiceCategory.Pharmacy,
            Description = $"{e.MedicationNameEn} x{e.Quantity} ({e.PrescriptionCode})",
            Amount = e.TotalPrice,
            Status = InvoiceStatus.Pending,
            RelatedReferenceCode = e.PrescriptionCode,
            PrescriptionId = e.PrescriptionId,
            CreatedBy = "Event:prescriptionCreated",
            CreatedAt = e.OccurredAt
        };
        _db.BillingInvoices.Add(invoice);
        }

        // 3. Notify Pharmacist & FinanceOfficer & Patient
        _db.Notifications.Add(new NotificationRecord
        {
            TitleEn = $"New Prescription: {e.PrescriptionCode}",
            TitleAm = $"አዲስ የመድኃኒት ማዘዣ: {e.PrescriptionCode}",
            MessageEn = $"{e.PatientName} prescribed {e.MedicationNameEn} x{e.Quantity} by {e.DoctorNameEn}.",
            MessageAm = $"ለ{e.PatientName} {e.MedicationNameAm} x{e.Quantity} በ{e.DoctorNameAm} ታዝዟል።",
            IsBroadcast = false,
            TargetRole = UserRole.Pharmacist,
            Channel = "Event:prescriptionCreated",
            SentBy = e.TriggeredBy,
            SentAt = e.OccurredAt
        });

        if (!e.CoveredFree && invoice != null)
        {
            _db.Notifications.Add(new NotificationRecord
            {
                TitleEn = $"New Pharmacy Bill: {invoice.InvoiceNumber}",
                TitleAm = $"አዲስ የፋርማሲ ክፍያ: {invoice.InvoiceNumber}",
                MessageEn = $"Invoice {invoice.InvoiceNumber} ({e.TotalPrice:0.00} ETB) created for {e.PatientName}.",
                MessageAm = $"ደረሰኝ {invoice.InvoiceNumber} ({e.TotalPrice:0.00} ብር) ለ{e.PatientName} ተዘጋጅቷል።",
                IsBroadcast = false,
                TargetRole = UserRole.FinanceOfficer,
                Channel = "Event:invoiceCreated",
                SentBy = "System",
                SentAt = e.OccurredAt
            });

            var patientUser = await _db.AppUsers.FirstOrDefaultAsync(u => u.Role == UserRole.Patient && u.PatientId == e.PatientId);
            _db.Notifications.Add(new NotificationRecord
            {
                TitleEn = $"Prescription & Bill Ready ({e.PrescriptionCode})",
                TitleAm = $"የመድኃኒት ማዘዣ እና ክፍያ ዝግጁ ነው ({e.PrescriptionCode})",
                MessageEn = $"Prescription {e.PrescriptionCode} ({e.MedicationNameEn} x{e.Quantity}) is ready. Please settle {e.TotalPrice:0.00} ETB at Finance before pickup at Pharmacy.",
                MessageAm = $"ማዘዣ {e.PrescriptionCode} ({e.MedicationNameAm} x{e.Quantity}) ተዘጋጅቷል። እባክዎ {e.TotalPrice:0.00} ብር በፋይናንስ ከፍለው ከፋርማሲ ይውሰዱ።",
                IsBroadcast = false,
                TargetRole = UserRole.Patient,
                TargetUserId = patientUser?.Id,
                TargetUserEmail = patientUser?.Email ?? e.PatientEmail,
                Channel = "Event:prescriptionCreated",
                SentBy = e.TriggeredBy,
                SentAt = e.OccurredAt
            });
        }
        else
        {
            var freePatientUser = await _db.AppUsers.FirstOrDefaultAsync(u => u.Role == UserRole.Patient && u.PatientId == e.PatientId);
            _db.Notifications.Add(new NotificationRecord
            {
                TitleEn = $"Free Prescription ({e.PrescriptionCode})",
                TitleAm = $"ነፃ የመድኃኒት ማዘዣ ({e.PrescriptionCode})",
                MessageEn = $"Prescription {e.PrescriptionCode} ({e.MedicationNameEn} x{e.Quantity}) is covered by free insurance. Collect it at the Pharmacy; no payment is required.",
                MessageAm = $"ማዘዣ {e.PrescriptionCode} ({e.MedicationNameAm} x{e.Quantity}) በነፃ ኢንሹራንስ የተሸፈነ ነው። ከፋርማሲ ይውሰዱ፤ ክፍያ የለም።",
                IsBroadcast = false,
                TargetRole = UserRole.Patient,
                TargetUserId = freePatientUser?.Id,
                TargetUserEmail = freePatientUser?.Email ?? e.PatientEmail,
                Channel = "Event:prescriptionCreated",
                SentBy = e.TriggeredBy,
                SentAt = e.OccurredAt
            });
        }

        await _db.SaveChangesAsync();

        await _hub.Clients.Groups("role-Pharmacist", "role-FinanceOfficer", "role-Doctor").SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "prescriptionCreated",
            referenceCode = e.PrescriptionCode,
            messageEn = $"Prescription {e.PrescriptionCode} issued -> Finance & Pharmacy notified",
            messageAm = $"ማዘዣ {e.PrescriptionCode} ተጽፏል -> ፋይናንስ እና ፋርማሲ ተነግሯል",
            occurredAt = e.OccurredAt
        });
    }

    public async Task OnMedicationDispensedAsync(object? sender, PrescriptionEventArgs e)
    {
        _db.EventLogs.Add(new EventLog
        {
            EventType = "medicationDispensed",
            EntityName = nameof(Prescription),
            EntityId = e.PrescriptionId,
            DescriptionEn = $"Medication dispensed for {e.PrescriptionCode} ({e.MedicationNameEn} x{e.Quantity}) to {e.PatientName} by {e.TriggeredBy}.",
            DescriptionAm = $"ለ{e.PatientName} መድኃኒት ({e.MedicationNameAm} x{e.Quantity}) በ{e.TriggeredBy} ተሰጥቷል።",
            TriggeredBy = e.TriggeredBy,
            OccurredAt = e.OccurredAt
        });

        if (e.RemainingStock <= e.ReorderLevel)
        {
            _db.EventLogs.Add(new EventLog
            {
                EventType = "medicationStockLow",
                EntityName = nameof(Medication),
                EntityId = e.MedicationId,
                DescriptionEn = $"Low stock alert: {e.MedicationNameEn} remaining stock is {e.RemainingStock} (reorder level: {e.ReorderLevel}).",
                DescriptionAm = $"ዝቅተኛ ክምችት ማስጠንቀቂያ: የ{e.MedicationNameAm} ክምችት {e.RemainingStock} ብቻ ቀርቷል።",
                TriggeredBy = "PharmacyInventory",
                OccurredAt = e.OccurredAt
            });

            _db.Notifications.Add(new NotificationRecord
            {
                TitleEn = $"Low Pharmacy Stock: {e.MedicationNameEn}",
                TitleAm = $"ዝቅተኛ የመድኃኒት ክምችት: {e.MedicationNameAm}",
                MessageEn = $"{e.MedicationNameEn} stock dropped to {e.RemainingStock} units. Please restock.",
                MessageAm = $"የ{e.MedicationNameAm} ክምችት ወደ {e.RemainingStock} ወርዷል። እባክዎ ክምችት ይጨምሩ።",
                IsBroadcast = false,
                TargetRole = UserRole.OperationsAdmin,
                Channel = "Event:medicationStockLow",
                SentBy = e.TriggeredBy,
                SentAt = e.OccurredAt
            });
        }

        await _db.SaveChangesAsync();

        await _hub.Clients.Groups("role-Pharmacist", "role-OperationsAdmin", "role-Doctor").SendAsync("ReceiveQueueUpdate", new
        {
            eventType = "medicationDispensed",
            referenceCode = e.PrescriptionCode,
            messageEn = $"Prescription {e.PrescriptionCode} dispensed",
            messageAm = $"መድኃኒት {e.PrescriptionCode} ተሰጥቷል",
            occurredAt = e.OccurredAt
        });
    }

    public async Task OnBillingEventAsync(object? sender, BillingEventArgs e)
    {
        _db.EventLogs.Add(new EventLog
        {
            EventType = e.EventName,
            EntityName = nameof(BillingInvoice),
            EntityId = e.InvoiceId,
            DescriptionEn = $"Invoice {e.InvoiceNumber} ({e.Category}, {e.Amount:0.00} ETB) for {e.PatientName}: {e.EventName}.",
            DescriptionAm = $"ደረሰኝ {e.InvoiceNumber} ({e.Amount:0.00} ብር) ለ{e.PatientName}: {e.EventName}።",
            TriggeredBy = e.TriggeredBy,
            OccurredAt = e.OccurredAt
        });

        if (e.EventName == "paymentCompleted")
        {
            var patientUser = await _db.AppUsers.FirstOrDefaultAsync(u => u.Role == UserRole.Patient && u.PatientId == e.PatientId);
            _db.Notifications.Add(new NotificationRecord
            {
                TitleEn = $"Payment Confirmed: {e.InvoiceNumber}",
                TitleAm = $"ክፍያ ተረጋግጧል: {e.InvoiceNumber}",
                MessageEn = $"Payment of {e.Amount:0.00} ETB via {e.PaymentMethod} confirmed for {e.Description}.",
                MessageAm = $"የ{e.Amount:0.00} ብር ክፍያ ለ{e.Description} ተረጋግጧል።",
                IsBroadcast = false,
                TargetRole = UserRole.Patient,
                TargetUserId = patientUser?.Id,
                TargetUserEmail = patientUser?.Email ?? e.PatientEmail,
                Channel = "Event:paymentCompleted",
                SentBy = e.TriggeredBy,
                SentAt = e.OccurredAt
            });

            if (e.Category == InvoiceCategory.Pharmacy)
            {
                _db.Notifications.Add(new NotificationRecord
                {
                    TitleEn = $"Pharmacy Payment Cleared: {e.InvoiceNumber}",
                    TitleAm = $"የፋርማሲ ክፍያ ተፈጽሟል: {e.InvoiceNumber}",
                    MessageEn = $"{e.PatientName} paid {e.Amount:0.00} ETB for {e.Description}. Ready to dispense.",
                    MessageAm = $"{e.PatientName} ለ{e.Description} ክፍያ ፈጽመዋል። መድኃኒቱን መስጠት ይቻላል።",
                    IsBroadcast = false,
                    TargetRole = UserRole.Pharmacist,
                    Channel = "Event:paymentCompleted",
                    SentBy = e.TriggeredBy,
                    SentAt = e.OccurredAt
                });
            }
        }

        await _db.SaveChangesAsync();

        await _hub.Clients.Groups("role-FinanceOfficer", "role-Pharmacist", "role-Doctor", "role-LabTechnician").SendAsync("ReceiveQueueUpdate", new
        {
            eventType = e.EventName,
            referenceCode = e.InvoiceNumber,
            messageEn = $"Invoice {e.InvoiceNumber}: {e.EventName}",
            messageAm = $"ደረሰኝ {e.InvoiceNumber}: {e.EventName}",
            occurredAt = e.OccurredAt
        });
    }
}

public class ReportGeneratedNotificationArgs : EventArgs
{
    public ReportEventArgs Event { get; init; } = new();
    public ReportBuildResult BuildResult { get; init; } = new();
}
