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
[Route("api/v1/care-requests")]
[Authorize(Roles = AppRoles.Patient)]
public sealed class CareRequestsController(DareCareDbContext db) : ControllerBase
{
    [HttpPost]
    [EnableRateLimiting("support-write")]
    public async Task<IActionResult> Create([FromBody] CreateCareRequest input, CancellationToken ct)
    {
        var city = input.City.Trim();
        var description = input.Description.Trim();
        var now = DateTimeOffset.UtcNow;
        if (city.Length < 2 || description.Length < 10 ||
            (input.PreferredStartsAt.HasValue &&
                (input.PreferredStartsAt <= now || input.PreferredStartsAt > now.AddDays(90))))
            return BadRequest(new { message = "Provide a city, care description and optional future time within 90 days." });

        if (input.ServiceId.HasValue &&
            !await db.CareServices.AnyAsync(s => s.Id == input.ServiceId && s.IsActive, ct))
            return BadRequest(new { message = "Care service is unavailable." });

        var request = new PatientCareRequest
        {
            PatientUserId = User.CurrentUserId(), ServiceId = input.ServiceId, City = city,
            Description = description, PreferredStartsAtUtc = input.PreferredStartsAt?.UtcDateTime
        };
        db.PatientCareRequests.Add(request);
        await db.SaveChangesAsync(ct);
        return StatusCode(StatusCodes.Status201Created, new { request.Id, status = "Pending", request.CreatedAtUtc });
    }
}
