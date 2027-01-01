namespace HospitalQueueSystem.Events;

public class AppointmentCancelledEventArgs : EventArgs
{
    public int AppointmentId { get; init; }
    public string ReferenceCode { get; init; } = string.Empty;
    public string PatientName { get; init; } = string.Empty;
    public int DoctorId { get; init; }
    public DateOnly AppointmentDate { get; init; }
    public string TimeSlot { get; init; } = string.Empty;
    public DateTime CancelledAt { get; init; } = DateTime.UtcNow;
}
