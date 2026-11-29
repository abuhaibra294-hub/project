using System.Data;
using DareCare.Api.Contracts;
using DareCare.Api.Security;
using DareCare.Api.Services;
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
[Route("api/v1/conversations")]
[Authorize(Roles = AppRoles.Patient + "," + AppRoles.Nurse)]
public sealed class ConversationsController(DareCareDbContext db, CareAttachmentScanner scanner) : ControllerBase
{
    private const int MaxFileBytes = 5 * 1024 * 1024;
    private static bool ValidPage(int page, int size) => page is >= 1 and <= 100000 && size is >= 1 and <= 50;
    private IQueryable<CareConversation> ForUser(Guid userId) => db.CareConversations.AsNoTracking()
        .Where(c => c.PatientUserId == userId || c.Nurse.UserId == userId);
    private IQueryable<ConversationRow> Summaries(Guid userId) =>
        ForUser(userId).Select(c => new ConversationRow
        {
            Id = c.Id, NurseProfileId = c.NurseProfileId, BookingId = c.BookingId, CreatedAtUtc = c.CreatedAtUtc,
            CounterpartyName = db.Users.Where(u => u.Id == (c.PatientUserId == userId ? c.Nurse.UserId : c.PatientUserId))
                .Select(u => u.FullName).First(),
            LatestMessage = c.Messages.OrderByDescending(m => m.CreatedAtUtc).ThenByDescending(m => m.Id)
                .Select(m => m.Text ?? "Attachment").FirstOrDefault(),
            LatestMessageAtUtc = c.Messages.Max(m => (DateTime?)m.CreatedAtUtc),
            UnreadCount = c.Messages.Count(m => m.SenderUserId != userId && m.ReadAtUtc == null)
        });

    [HttpGet]
    public async Task<IActionResult> All([FromQuery] string? query, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        if (!ValidPage(page, pageSize) || query?.Length > 100) return BadRequest();
        var rows = Summaries(User.CurrentUserId());
        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim().ToUpperInvariant();
            rows = rows.Where(c => c.CounterpartyName.ToUpper().Contains(term) ||
                (c.LatestMessage != null && c.LatestMessage.ToUpper().Contains(term)));
        }
        var total = await rows.CountAsync(ct);
        var items = await rows.OrderByDescending(c => c.LatestMessageAtUtc ?? c.CreatedAtUtc).ThenBy(c => c.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { page, pageSize, total, items = items.Select(c => c.ToResponse()) });
    }

    [HttpPost]
    [Authorize(Roles = AppRoles.Patient)]
    [EnableRateLimiting("care-message")]
    public async Task<ActionResult<ConversationResponse>> Open([FromBody] OpenConversationRequest input, CancellationToken ct)
    {
        var userId = User.CurrentUserId();
        if (input.NurseProfileId == Guid.Empty || input.BookingId == Guid.Empty) return BadRequest();
        var nurseExists = await db.Nurses.AnyAsync(n => n.Id == input.NurseProfileId && n.IsApproved &&
            db.Users.Any(u => u.Id == n.UserId && u.IsActive && !u.IsPendingInvitation), ct);
        if (!nurseExists) return NotFound();
        if (input.BookingId.HasValue && !await db.Bookings.AnyAsync(b => b.Id == input.BookingId.Value &&
            b.PatientUserId == userId && b.NurseProfileId == input.NurseProfileId, ct))
            return NotFound();
        var existing = Summaries(userId).Where(c => c.NurseProfileId == input.NurseProfileId &&
            c.BookingId == input.BookingId && db.CareConversations.Any(x => x.Id == c.Id && x.PatientUserId == userId));
        var row = await existing.SingleOrDefaultAsync(ct);
        if (row is not null) return Ok(row.ToResponse());
        var conversation = new CareConversation
        {
            PatientUserId = userId, NurseProfileId = input.NurseProfileId, BookingId = input.BookingId
        };
        db.Add(conversation);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (DbConflict.IsUniqueViolation(ex))
        {
            var created = await existing.SingleAsync(ct);
            return Ok(created.ToResponse());
        }
        var response = await Summaries(userId).SingleAsync(c => c.Id == conversation.Id, ct);
        return CreatedAtAction(nameof(Messages), new { id = conversation.Id }, response.ToResponse());
    }

    [HttpGet("{id:guid}/messages")]
    public async Task<IActionResult> Messages(Guid id, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        if (!ValidPage(page, pageSize)) return BadRequest();
        if (!await ForUser(User.CurrentUserId()).AnyAsync(c => c.Id == id, ct)) return NotFound();
        var query = db.CareMessages.AsNoTracking().Where(m => m.ConversationId == id);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(m => m.CreatedAtUtc).ThenByDescending(m => m.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(m => new CareMessageResponse(m.Id, m.SenderUserId, m.Text,
                m.Attachments.OrderBy(a => a.Id).Select(a =>
                    new CareAttachmentResponse(a.Id, a.FileName, a.ContentType, a.Size)).ToList(),
                m.CreatedAtUtc)).ToListAsync(ct);
        return Ok(new { page, pageSize, total, items });
    }

    [HttpPost("{id:guid}/messages")]
    [EnableRateLimiting("care-message")]
    public async Task<ActionResult<CareMessageResponse>> Send(Guid id, [FromBody] SendCareMessageRequest input, CancellationToken ct)
    {
        var sender = User.CurrentUserId();
        var participants = await ForUser(sender).Where(c => c.Id == id)
            .Select(c => new { c.PatientUserId, NurseUserId = c.Nurse.UserId }).SingleOrDefaultAsync(ct);
        if (participants is null) return NotFound();
        var recipient = participants.PatientUserId == sender ? participants.NurseUserId : participants.PatientUserId;
        if (!await db.Users.AnyAsync(u => u.Id == recipient && u.IsActive, ct))
            return Conflict(new { message = "The other participant is unavailable." });
        var text = string.IsNullOrWhiteSpace(input.Text) ? null : input.Text.Trim();
        var attachmentIds = input.AttachmentIds ?? [];
        if ((text is null && attachmentIds.Length == 0) || attachmentIds.Contains(Guid.Empty) ||
            attachmentIds.Distinct().Count() != attachmentIds.Length)
            return BadRequest(new { message = "Provide message text or distinct attachments." });

        var message = new CareMessage { ConversationId = id, SenderUserId = sender, Text = text };
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var expiresBefore = message.CreatedAtUtc.AddHours(-24);
            var pending = db.CareMessageAttachments.Where(a => a.ConversationId == id &&
                a.UploaderUserId == sender && a.MessageId == null && a.CreatedAtUtc > expiresBefore &&
                attachmentIds.Contains(a.Id));
            var attachments = attachmentIds.Length == 0 ? [] : await pending
                .Select(a => new CareAttachmentResponse(a.Id, a.FileName, a.ContentType, a.Size)).ToListAsync(ct);
            if (attachments.Count != attachmentIds.Length)
                return BadRequest(new { message = "One or more attachments are unavailable." });
            db.CareMessages.Add(message);
            if (await PatientNotificationRules.MessagesEnabled(db, recipient, ct))
                db.Notifications.Add(new UserNotification
                {
                    RecipientUserId = recipient, Title = "New care message",
                    Message = "You have a new message in a private care conversation.",
                    ReferenceType = "Conversation", ReferenceId = id
                });
            await db.SaveChangesAsync(ct);
            if (attachments.Count > 0 && await pending.ExecuteUpdateAsync(
                a => a.SetProperty(x => x.MessageId, message.Id), ct) != attachments.Count)
                return Conflict(new { message = "An attachment has already been sent." });
            await tx.CommitAsync(ct);
            return CreatedAtAction(nameof(Messages), new { id },
                new CareMessageResponse(message.Id, sender, text, attachments, message.CreatedAtUtc));
        }
        catch (Exception ex) when (DbConflict.IsRetryableWriteConflict(ex))
        {
            return Conflict(new { message = "The conversation changed. Refresh before retrying." });
        }
    }

    [HttpPost("{id:guid}/attachments")]
    [EnableRateLimiting("care-attachment")]
    [RequestSizeLimit(MaxFileBytes + 65536)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxFileBytes)]
    public async Task<ActionResult<CareAttachmentResponse>> Upload(Guid id,
        [FromForm] UploadCareAttachmentRequest input, CancellationToken ct)
    {
        var sender = User.CurrentUserId();
        if (!await ForUser(sender).AnyAsync(c => c.Id == id, ct)) return NotFound();
        var file = input.File;
        var fileName = Path.GetFileName(file.FileName.Replace('\\', '/'));
        var contentType = PrivatePrescriptionStorage.ContentTypeFor(fileName);
        if (file.Length is <= 0 or > MaxFileBytes || fileName.Length is < 1 or > 180 ||
            fileName.Any(char.IsControl) || contentType is null)
            return BadRequest(new { message = "Upload a PDF, PNG or JPEG no larger than 5 MiB." });
        var bytes = new byte[checked((int)file.Length)];
        await using (var source = file.OpenReadStream())
            await source.ReadExactlyAsync(bytes.AsMemory(), ct);
        if (!PrivatePrescriptionStorage.IsSupportedHeader(fileName, bytes))
            return BadRequest(new { message = "Attachment contents do not match its extension." });
        var scan = await scanner.ScanAsync(bytes, ct);
        if (scan == AttachmentScanResult.Unavailable)
            return StatusCode(503, new { message = "Attachment scanning is temporarily unavailable." });
        if (scan == AttachmentScanResult.Infected)
            return BadRequest(new { message = "Attachment did not pass security scanning." });

        var pending = db.CareMessageAttachments.Where(a => a.UploaderUserId == sender && a.MessageId == null);
        var now = DateTime.UtcNow;
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await pending.Where(a => a.CreatedAtUtc <= now.AddHours(-24)).ExecuteDeleteAsync(ct);
            if (await pending.CountAsync(ct) >= 8)
                return Conflict(new { message = "Send your existing uploads before uploading more files." });
            var attachment = new CareMessageAttachment
            {
                ConversationId = id, UploaderUserId = sender, ContentType = contentType,
                FileName = fileName, Bytes = bytes, Size = bytes.Length, CreatedAtUtc = now
            };
            db.CareMessageAttachments.Add(attachment);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return CreatedAtAction(nameof(Download), new { id, attachmentId = attachment.Id },
                new CareAttachmentResponse(attachment.Id, fileName, contentType, bytes.Length));
        }
        catch (Exception ex) when (DbConflict.IsRetryableWriteConflict(ex))
        {
            return Conflict(new { message = "The conversation changed. Refresh before retrying." });
        }
    }

    [HttpGet("{id:guid}/attachments/{attachmentId:guid}")]
    public async Task<IActionResult> Download(Guid id, Guid attachmentId, CancellationToken ct)
    {
        var userId = User.CurrentUserId();
        if (!await ForUser(userId).AnyAsync(c => c.Id == id, ct)) return NotFound();
        var cutoff = DateTime.UtcNow.AddHours(-24);
        var file = await db.CareMessageAttachments.AsNoTracking().Where(a => a.Id == attachmentId &&
            a.ConversationId == id && (a.MessageId != null || (a.UploaderUserId == userId && a.CreatedAtUtc > cutoff)))
            .Select(a => new { a.Bytes, a.ContentType, a.FileName }).SingleOrDefaultAsync(ct);
        if (file is null) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(file.Bytes, file.ContentType, file.FileName);
    }

    [HttpPatch("{id:guid}/read")]
    public async Task<ActionResult<ReadStateResponse>> MarkRead(Guid id, CancellationToken ct)
    {
        var userId = User.CurrentUserId();
        if (!await ForUser(userId).AnyAsync(c => c.Id == id, ct)) return NotFound();
        var now = DateTime.UtcNow;
        var marked = await db.CareMessages.Where(m => m.ConversationId == id && m.SenderUserId != userId &&
            m.ReadAtUtc == null && m.CreatedAtUtc <= now)
            .ExecuteUpdateAsync(m => m.SetProperty(x => x.ReadAtUtc, now), ct);
        return Ok(new ReadStateResponse(marked));
    }

    private sealed class ConversationRow
    {
        public Guid Id { get; init; }
        public Guid NurseProfileId { get; init; }
        public Guid? BookingId { get; init; }
        public DateTime CreatedAtUtc { get; init; }
        public string CounterpartyName { get; init; } = string.Empty;
        public string? LatestMessage { get; init; }
        public DateTime? LatestMessageAtUtc { get; init; }
        public int UnreadCount { get; init; }

        public ConversationResponse ToResponse() =>
            new(Id, NurseProfileId, BookingId, CounterpartyName, LatestMessage, LatestMessageAtUtc, UnreadCount);
    }
}
