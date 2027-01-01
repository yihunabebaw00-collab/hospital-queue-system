namespace HospitalQueueSystem.Events;

public delegate Task AsyncEventHandler<in TEventArgs>(object? sender, TEventArgs e)
    where TEventArgs : EventArgs;

public class AppointmentBookedEventArgs : EventArgs
{
    public int AppointmentId { get; init; }
    public string ReferenceCode { get; init; } = string.Empty;
    public string PatientName { get; init; } = string.Empty;
    public string DoctorNameEn { get; init; } = string.Empty;
    public string DoctorNameAm { get; init; } = string.Empty;
    public string DepartmentCode { get; init; } = string.Empty;
    public DateOnly AppointmentDate { get; init; }
    public string TimeSlot { get; init; } = string.Empty;
    public DateTime BookedAt { get; init; } = DateTime.UtcNow;
}
