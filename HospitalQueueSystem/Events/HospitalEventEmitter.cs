using HospitalQueueSystem.Services;

namespace HospitalQueueSystem.Events;

/// <summary>
/// Central loose-coupled event emitter for Hospital domain events:
/// doctorAdded, scheduleUpdated, doctorOnLeave, doctorDeleted,
/// reportRequested, reportGenerated, referralCreated, referralApproved, referralCancelled.
/// </summary>
public class HospitalEventEmitter
{
    private readonly ReportQueueChannel _reportQueue;

    public event AsyncEventHandler<DoctorLifecycleEventArgs>? DoctorLifecycleChanged;
    public event AsyncEventHandler<ReportEventArgs>? ReportRequested;
    public event AsyncEventHandler<ReportGeneratedNotificationArgs>? ReportGenerated;
    public event AsyncEventHandler<ReferralEventArgs>? ReferralCreated;
    public event AsyncEventHandler<ReferralEventArgs>? ReferralReviewed;
    public event AsyncEventHandler<PrescriptionEventArgs>? PrescriptionCreated;
    public event AsyncEventHandler<PrescriptionEventArgs>? MedicationDispensed;
    public event AsyncEventHandler<BillingEventArgs>? BillingChanged;

    public HospitalEventEmitter(DomainEventSubscribers subscribers, ReportQueueChannel reportQueue)
    {
        _reportQueue = reportQueue;

        DoctorLifecycleChanged += subscribers.OnDoctorLifecycleChangedAsync;
        ReportRequested += subscribers.OnReportRequestedAsync;
        ReportGenerated += subscribers.OnReportGeneratedAsync;
        ReferralCreated += subscribers.OnReferralCreatedAsync;
        ReferralReviewed += subscribers.OnReferralReviewedAsync;
        PrescriptionCreated += subscribers.OnPrescriptionCreatedAsync;
        MedicationDispensed += subscribers.OnMedicationDispensedAsync;
        BillingChanged += subscribers.OnBillingEventAsync;
    }

    public async Task EmitDoctorEventAsync(DoctorLifecycleEventArgs args)
    {
        if (DoctorLifecycleChanged != null)
            await DoctorLifecycleChanged.Invoke(this, args);
    }

    public async Task EmitReportRequestedAsync(ReportEventArgs args)
    {
        if (ReportRequested != null)
            await ReportRequested.Invoke(this, args);

        await _reportQueue.EnqueueAsync(args.ReportId);
    }

    public async Task EmitReportGeneratedAsync(ReportGeneratedNotificationArgs args)
    {
        if (ReportGenerated != null)
            await ReportGenerated.Invoke(this, args);
    }

    public async Task EmitReferralCreatedAsync(ReferralEventArgs args)
    {
        if (ReferralCreated != null)
            await ReferralCreated.Invoke(this, args);
    }

    public async Task EmitReferralReviewedAsync(ReferralEventArgs args)
    {
        if (ReferralReviewed != null)
            await ReferralReviewed.Invoke(this, args);
    }

    public async Task EmitPrescriptionCreatedAsync(PrescriptionEventArgs args)
    {
        if (PrescriptionCreated != null)
            await PrescriptionCreated.Invoke(this, args);
    }

    public async Task EmitMedicationDispensedAsync(PrescriptionEventArgs args)
    {
        if (MedicationDispensed != null)
            await MedicationDispensed.Invoke(this, args);
    }

    public async Task EmitBillingEventAsync(BillingEventArgs args)
    {
        if (BillingChanged != null)
            await BillingChanged.Invoke(this, args);
    }
}
