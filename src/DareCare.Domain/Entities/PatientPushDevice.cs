namespace DareCare.Domain.Entities;

public sealed class PatientPushDevice
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PatientUserId { get; set; }
    public string Token { get; set; } = string.Empty;
    public string TokenHash { get; set; } = string.Empty;
    public string Platform { get; set; } = string.Empty;
}
