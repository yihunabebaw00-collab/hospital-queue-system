namespace HospitalQueueSystem.Models;

public enum UserRole
{
    Patient = 0,
    Doctor = 1,
    Receptionist = 2,
    OperationsAdmin = 3,
    SupportAdmin = 4,
    SuperAdmin = 5,
    FinanceOfficer = 6,
    Pharmacist = 7,
    LabTechnician = 8
}

public enum AppointmentStatus
{
    Booked = 0,
    CheckedIn = 1,
    Completed = 2,
    Cancelled = 3,
    NoShow = 4
}

public enum QueueStatus
{
    Waiting = 0,
    Called = 1,
    InConsultation = 2,
    Completed = 3,
    NoShow = 4,
    Cancelled = 5,
    Skipped = 6,
    AwaitingPayment = 7,
    AtLaboratory = 8,
    Expired = 9
}

public enum PriorityLevel
{
    Normal = 0,
    Urgent = 1,
    Emergency = 2
}

public enum ReportStatus
{
    Requested = 0,
    Generated = 1,
    Failed = 2
}

public enum ReferralType
{
    InternalDoctor = 0,
    Specialist = 1,
    ExternalHospital = 2,
    Laboratory = 3
}

public enum ReferralStatus
{
    Pending = 0,
    Approved = 1,
    Cancelled = 2,
    Rejected = 3
}

public enum InvoiceStatus
{
    Pending = 0,
    Paid = 1,
    Cancelled = 2,
    Waived = 3,
    Refunded = 4
}

public enum PaymentMethod
{
    Cash = 0,
    Card = 1,
    MobileMoney = 2,
    Insurance = 3
}

public enum InvoiceCategory
{
    Consultation = 0,
    Pharmacy = 1,
    Laboratory = 2,
    Procedure = 3
}

public enum PrescriptionStatus
{
    Pending = 0,
    Dispensed = 1,
    Cancelled = 2
}

public enum LabOrderStatus
{
    AwaitingPayment = 0,
    Pending = 1,
    Completed = 2,
    Cancelled = 3,
    Rejected = 4
}

/// <summary>How the patient's visit is covered when they join the doctor's queue.</summary>
public enum CoverageType
{
    FreeInsurance = 0,
    WithPayment = 1
}

/// <summary>Payment state of a queue ticket (only relevant for WithPayment tickets).</summary>
public enum QueuePaymentStatus
{
    NotRequired = 0,   // Free insurance - verified CBHI/insurance coverage
    NotRequested = 1,  // With payment - doctor has not yet referred the patient to Finance
    Pending = 2,       // Referred to Finance - waiting for Finance to confirm payment
    Paid = 3           // Finance confirmed payment - patient may be treated
}
