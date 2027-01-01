using HospitalQueueSystem.Models;

namespace HospitalQueueSystem.Events;

public class PatientCheckedInEventArgs : EventArgs
{
    public int TicketId { get; init; }
    public string TicketNumber { get; init; } = string.Empty;
    public string PatientName { get; init; } = string.Empty;
    public int DoctorId { get; init; }
    public string DepartmentCode { get; init; } = string.Empty;
    public string RoomNumber { get; init; } = string.Empty;
    public PriorityLevel Priority { get; init; }
    public bool IsWalkIn { get; init; }
    public DateTime CheckedInAt { get; init; } = DateTime.UtcNow;
}
