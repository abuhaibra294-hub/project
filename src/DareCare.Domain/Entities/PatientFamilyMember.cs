namespace DareCare.Domain.Entities;

public sealed class PatientFamilyMember
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PatientUserId { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string Relationship { get; set; } = string.Empty;
    public string? CareNotes { get; set; }
}
