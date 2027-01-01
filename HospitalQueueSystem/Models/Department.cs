using System.ComponentModel.DataAnnotations;

namespace HospitalQueueSystem.Models;

public class Department
{
    public int Id { get; set; }

    [Required, MaxLength(12)]
    public string Code { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string NameEn { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string NameAm { get; set; } = string.Empty;

    [MaxLength(250)]
    public string DescriptionEn { get; set; } = string.Empty;

    [MaxLength(250)]
    public string DescriptionAm { get; set; } = string.Empty;

    public ICollection<Doctor> Doctors { get; set; } = new List<Doctor>();

    public string GetName(bool isAmharic) => isAmharic ? NameAm : NameEn;
    public string GetDescription(bool isAmharic) => isAmharic ? DescriptionAm : DescriptionEn;
}
