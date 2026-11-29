using DareCare.Application.Contracts;
using DareCare.Domain;
using DareCare.Domain.Entities;
using DareCare.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DareCare.Api.Controllers;

[ApiController]
[Route("api/v1/posts")]
public sealed class PostsController(DareCareDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> All([FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        if (page is < 1 or > 100000 || pageSize is < 1 or > 50) return BadRequest();
        var posts = db.CarePosts.AsNoTracking();
        return Ok(new { page, pageSize, total = await posts.CountAsync(ct),
            items = await posts.OrderByDescending(p => p.PublishedAtUtc).ThenBy(p => p.Id)
                .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct) });
    }

    [HttpPost]
    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> Publish([FromBody] PublishCarePostRequest input, CancellationToken ct)
    {
        var title = input.Title.Trim();
        var body = input.Body.Trim();
        if (title.Length < 3 || body.Length < 10) return BadRequest();
        var post = new CarePost { Title = title, Body = body, AuthorDisplayName = "DareCare" };
        db.CarePosts.Add(post);
        if (input.NotifyCareTip)
        {
            var recipients = await db.PatientNotificationPreferences.AsNoTracking()
                .Where(p => p.CareTips && db.Users.Any(u => u.Id == p.PatientUserId && u.IsActive))
                .Select(p => p.PatientUserId).ToListAsync(ct);
            db.Notifications.AddRange(recipients.Select(id => new UserNotification
            {
                RecipientUserId = id, Title = "New DareCare tip", Message = "Open DareCare to read the new tip.",
                ReferenceType = "Post", ReferenceId = post.Id
            }));
        }
        await db.SaveChangesAsync(ct);
        return StatusCode(StatusCodes.Status201Created, post);
    }
}
