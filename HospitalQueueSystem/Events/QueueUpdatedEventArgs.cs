namespace HospitalQueueSystem.Events;

public class QueueUpdatedEventArgs : EventArgs
{
    public string Reason { get; init; } = string.Empty;
    public string DepartmentCode { get; init; } = string.Empty;
    public string? TicketNumber { get; init; }
    public string DescriptionEn { get; init; } = string.Empty;
    public string DescriptionAm { get; init; } = string.Empty;
    public string TriggeredBy { get; init; } = "System";
    public DateTime UpdatedAt { get; init; } = DateTime.UtcNow;
}
