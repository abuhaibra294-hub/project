namespace DareCare.Domain.Entities;

public sealed class PatientNotificationPreference
{
    public Guid PatientUserId { get; set; }
    public bool BookingUpdates { get; set; } = true;
    public bool VisitReminders { get; set; } = true;
    public bool Messages { get; set; } = true;
    public bool CareTips { get; set; }
    public bool PushEnabled { get; set; }
    public bool EmailEnabled { get; set; }
}
