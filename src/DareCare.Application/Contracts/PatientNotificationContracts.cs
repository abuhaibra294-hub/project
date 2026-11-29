using System.ComponentModel.DataAnnotations;

namespace DareCare.Application.Contracts;

public sealed class NotificationPreferences
{
    [Required] public bool? BookingUpdates { get; set; }
    [Required] public bool? VisitReminders { get; set; }
    [Required] public bool? Messages { get; set; }
    [Required] public bool? CareTips { get; set; }
    [Required] public bool? PushEnabled { get; set; }
    [Required] public bool? EmailEnabled { get; set; }
}

public sealed class RegisterPushTokenRequest
{
    [Required, StringLength(512, MinimumLength = 8)]
    public string Token { get; set; } = string.Empty;
    [Required, StringLength(12)]
    public string Platform { get; set; } = string.Empty;
}
