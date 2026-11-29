using System.Security.Cryptography;
using System.Text;
using DareCare.Api.Security;
using DareCare.Application.Contracts;
using DareCare.Domain;
using DareCare.Domain.Entities;
using DareCare.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace DareCare.Api.Controllers;

[ApiController]
[Route("api/v1/devices/push-token")]
[Authorize(Roles = AppRoles.Patient)]
public sealed class PushDevicesController(DareCareDbContext db) : ControllerBase
{
    [HttpPost]
    [EnableRateLimiting("care-message")]
    public async Task<IActionResult> Register([FromBody] RegisterPushTokenRequest input, CancellationToken ct)
    {
        var platform = input.Platform.Trim().ToLowerInvariant();
        var token = input.Token.Trim();
        if (platform is not ("android" or "ios" or "web") || token.Length < 8 ||
            token.Any(c => c <= ' ' || c > '~'))
            return BadRequest(new { message = "Provide a valid platform and registration token." });
        var id = User.CurrentUserId();
        if (!await db.PatientNotificationPreferences.AnyAsync(p => p.PatientUserId == id && p.PushEnabled, ct))
            return Conflict(new { message = "Enable push notifications before registering the device." });
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        var row = await db.PatientPushDevices.SingleOrDefaultAsync(d => d.TokenHash == hash, ct);
        if (row is not null)
        {
            if (row.PatientUserId != id)
                return Conflict(new { message = "The device token is already registered to another account." });
            row.Platform = platform;
            await db.SaveChangesAsync(ct);
            return Ok(new { row.Id, row.Platform });
        }
        row = new PatientPushDevice { PatientUserId = id, Token = token, TokenHash = hash, Platform = platform };
        db.Add(row);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (DbConflict.IsUniqueViolation(ex))
        { return Conflict(new { message = "The device changed concurrently. Retry registration." }); }
        return StatusCode(201, new { row.Id, row.Platform });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct)
    {
        var userId = User.CurrentUserId();
        var removed = await db.PatientPushDevices.Where(d => d.Id == id && d.PatientUserId == userId)
            .ExecuteDeleteAsync(ct);
        return removed == 0 ? NotFound() : NoContent();
    }
}
