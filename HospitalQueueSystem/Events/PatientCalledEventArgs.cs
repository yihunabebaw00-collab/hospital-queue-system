using HospitalQueueSystem.Models;

namespace HospitalQueueSystem.Events;

public class PatientCalledEventArgs : EventArgs
{
    public int TicketId { get; init; }
    public string TicketNumber { get; init; } = string.Empty;
    public string PatientName { get; init; } = string.Empty;
    public int DoctorId { get; init; }
    public string DoctorNameEn { get; init; } = string.Empty;
    public string DoctorNameAm { get; init; } = string.Empty;
    public string DepartmentCode { get; init; } = string.Empty;
    public string DepartmentNameEn { get; init; } = string.Empty;
    public string DepartmentNameAm { get; init; } = string.Empty;
    public string RoomNumber { get; init; } = string.Empty;
    public PriorityLevel Priority { get; init; }
    public DateTime CalledAt { get; init; } = DateTime.UtcNow;
}
