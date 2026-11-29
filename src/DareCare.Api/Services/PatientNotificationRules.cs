using DareCare.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DareCare.Api.Services;

internal static class PatientNotificationRules
{
    public static async Task<bool> MessagesEnabled(DareCareDbContext db, Guid recipient, CancellationToken ct) =>
        !await db.PatientNotificationPreferences.AnyAsync(p => p.PatientUserId == recipient && !p.Messages, ct);

    public static async Task<bool> BookingUpdatesEnabled(DareCareDbContext db, Guid recipient, CancellationToken ct) =>
        !await db.PatientNotificationPreferences.AnyAsync(p => p.PatientUserId == recipient && !p.BookingUpdates, ct);
}
