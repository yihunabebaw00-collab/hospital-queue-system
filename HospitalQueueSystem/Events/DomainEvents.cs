using HospitalQueueSystem.Models;

namespace HospitalQueueSystem.Events;

public class DoctorLifecycleEventArgs : EventArgs
{
    public string EventName { get; init; } = string.Empty; // doctorAdded, scheduleUpdated, doctorOnLeave, doctorDeleted
    public int DoctorId { get; init; }
    public string DoctorNameEn { get; init; } = string.Empty;
    public string DoctorNameAm { get; init; } = string.Empty;
    public string DetailsEn { get; init; } = string.Empty;
    public string DetailsAm { get; init; } = string.Empty;
    public string TriggeredBy { get; init; } = string.Empty;
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
}

public class ReportEventArgs : EventArgs
{
    public string EventName { get; init; } = string.Empty; // reportRequested, reportGenerated
    public int ReportId { get; init; }
    public string ReportType { get; init; } = string.Empty;
    public string TitleEn { get; init; } = string.Empty;
    public string TitleAm { get; init; } = string.Empty;
    public string? SummaryText { get; init; }
    public DateOnly DateFrom { get; init; }
    public DateOnly DateTo { get; init; }
    public string TriggeredBy { get; init; } = string.Empty;
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
}

public class ReferralEventArgs : EventArgs
{
    public string EventName { get; init; } = string.Empty; // referralCreated, referralApproved, referralCancelled
    public int ReferralId { get; init; }
    public string ReferenceCode { get; init; } = string.Empty;
    public ReferralType ReferralType { get; init; }
    public int PatientId { get; init; }
    public string PatientName { get; init; } = string.Empty;
    public string? PatientEmail { get; init; }
    public string PatientPhone { get; init; } = string.Empty;
    public int FromDoctorId { get; init; }
    public string FromDoctorNameEn { get; init; } = string.Empty;
    public string FromDoctorNameAm { get; init; } = string.Empty;
    public int? ToDoctorId { get; init; }
    public string? ToDoctorNameEn { get; init; }
    public string? ToDoctorNameAm { get; init; }
    public string? TargetFacilityOrSpecialty { get; init; }
    public string Reason { get; init; } = string.Empty;
    public string TriggeredBy { get; init; } = string.Empty;
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
}

public class PrescriptionEventArgs : EventArgs
{
    public string EventName { get; init; } = string.Empty; // prescriptionCreated, medicationDispensed, medicationStockLow
    public int PrescriptionId { get; init; }
    public string PrescriptionCode { get; init; } = string.Empty;
    public int PatientId { get; init; }
    public string PatientName { get; init; } = string.Empty;
    public string? PatientEmail { get; init; }
    public int DoctorId { get; init; }
    public string DoctorNameEn { get; init; } = string.Empty;
    public string DoctorNameAm { get; init; } = string.Empty;
    public int MedicationId { get; init; }
    public string MedicationNameEn { get; init; } = string.Empty;
    public string MedicationNameAm { get; init; } = string.Empty;
    public int Quantity { get; init; }
    public decimal TotalPrice { get; init; }
    public int RemainingStock { get; init; }
    public int ReorderLevel { get; init; }
    /// <summary>Free-insurance patient: no pharmacy invoice / payment is created.</summary>
    public bool CoveredFree { get; init; }
    public string TriggeredBy { get; init; } = string.Empty;
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
}

public class BillingEventArgs : EventArgs
{
    public string EventName { get; init; } = string.Empty; // invoiceCreated, paymentCompleted, invoiceCancelled
    public int InvoiceId { get; init; }
    public string InvoiceNumber { get; init; } = string.Empty;
    public int PatientId { get; init; }
    public string PatientName { get; init; } = string.Empty;
    public string? PatientEmail { get; init; }
    public InvoiceCategory Category { get; init; }
    public string Description { get; init; } = string.Empty;
    public decimal Amount { get; init; }
    public PaymentMethod? PaymentMethod { get; init; }
    public string TriggeredBy { get; init; } = string.Empty;
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
}
