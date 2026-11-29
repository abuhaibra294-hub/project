using DareCare.Api.Security;
using DareCare.Application.Contracts;
using DareCare.Domain;
using DareCare.Domain.Entities;
using DareCare.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DareCare.Api.Controllers;

[ApiController]
[Route("api/v1/patients/me/notification-preferences")]
[Authorize(Roles = AppRoles.Patient)]
public sealed class PatientNotificationPreferencesController(DareCareDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var id = User.CurrentUserId();
        var preferences = await db.PatientNotificationPreferences.AsNoTracking()
            .SingleOrDefaultAsync(p => p.PatientUserId == id, ct);
        return Ok(ToResponse(preferences ?? new PatientNotificationPreference()));
    }

    [HttpPut]
    public async Task<IActionResult> Update([FromBody] NotificationPreferences input, CancellationToken ct)
    {
        var id = User.CurrentUserId();
        var preferences = await db.PatientNotificationPreferences.SingleOrDefaultAsync(p => p.PatientUserId == id, ct);
        if (preferences is null)
        {
            preferences = new PatientNotificationPreference { PatientUserId = id };
            db.Add(preferences);
        }
        preferences.BookingUpdates = input.BookingUpdates!.Value;
        preferences.VisitReminders = input.VisitReminders!.Value;
        preferences.Messages = input.Messages!.Value;
        preferences.CareTips = input.CareTips!.Value;
        preferences.PushEnabled = input.PushEnabled!.Value;
        preferences.EmailEnabled = input.EmailEnabled!.Value;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (DbConflict.IsUniqueViolation(ex))
        { return Conflict(new { message = "Preferences changed concurrently. Reload and retry." }); }
        return Ok(ToResponse(preferences));
    }

    private static NotificationPreferences ToResponse(PatientNotificationPreference p) => new()
    {
        BookingUpdates = p.BookingUpdates, VisitReminders = p.VisitReminders, Messages = p.Messages,
        CareTips = p.CareTips, PushEnabled = p.PushEnabled, EmailEnabled = p.EmailEnabled
    };
}
