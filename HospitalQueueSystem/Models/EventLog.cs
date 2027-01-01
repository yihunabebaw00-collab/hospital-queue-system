using System.ComponentModel.DataAnnotations;

namespace HospitalQueueSystem.Models;

public class EventLog
{
    public int Id { get; set; }

    [Required, MaxLength(60)]
    public string EventType { get; set; } = string.Empty;

    [Required, MaxLength(60)]
    public string EntityName { get; set; } = string.Empty;

    public int? EntityId { get; set; }

    [Required, MaxLength(400)]
    public string DescriptionEn { get; set; } = string.Empty;

    [Required, MaxLength(400)]
    public string DescriptionAm { get; set; } = string.Empty;

    [MaxLength(80)]
    public string TriggeredBy { get; set; } = "System";

    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;

    public string GetDescription(bool isAmharic) => isAmharic ? DescriptionAm : DescriptionEn;
}
