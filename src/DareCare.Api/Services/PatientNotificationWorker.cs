using System.Data;
using DareCare.Domain;
using DareCare.Domain.Entities;
using DareCare.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DareCare.Api.Services;

public sealed class PatientNotificationWorker(
    IServiceScopeFactory scopeFactory, TimeProvider clock, ILogger<PatientNotificationWorker> logger) : BackgroundService
{
    private async Task RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DareCareDbContext>();
        var now = clock.GetUtcNow().UtcDateTime;
        await AddReminders(db, now, ct);
        await db.CareMessageAttachments.Where(a => a.MessageId == null && a.CreatedAtUtc <= now.AddHours(-24))
            .ExecuteDeleteAsync(ct);

        var mail = scope.ServiceProvider.GetRequiredService<AccountEmailService>();
        var push = scope.ServiceProvider.GetRequiredService<FirebaseCarePush>();
        if (mail.IsConfigured || push.IsConfigured)
            await Deliver(db, mail, push, now, ct);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        do
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Patient notification job will retry ({ErrorType}).", ex.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private static async Task AddReminders(DareCareDbContext db, DateTime now, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var end = now.AddHours(24);
        var visits = await db.Bookings.AsNoTracking()
            .Where(b => b.Status == BookingStatus.Accepted && b.Slot.StartsAtUtc > now && b.Slot.StartsAtUtc <= end &&
                db.Users.Any(u => u.Id == b.PatientUserId && u.IsActive) &&
                !db.PatientNotificationPreferences.Any(p => p.PatientUserId == b.PatientUserId && !p.VisitReminders) &&
                !db.Notifications.Any(n => n.RecipientUserId == b.PatientUserId && n.ReferenceId == b.Id &&
                    n.ReminderSlotId == b.AvailabilitySlotId))
            .OrderBy(b => b.Slot.StartsAtUtc).Take(100)
            .Select(b => new { b.Id, b.PatientUserId, b.AvailabilitySlotId }).ToListAsync(ct);
        if (visits.Count == 0) return;
        db.Notifications.AddRange(visits.Select(v => new UserNotification
        {
            RecipientUserId = v.PatientUserId, Title = "Upcoming home-care visit",
            Message = "Your confirmed visit is within the next 24 hours. Open the booking for the time and details.",
            ReferenceType = "Booking", ReferenceId = v.Id, ReminderSlotId = v.AvailabilitySlotId, CreatedAtUtc = now
        }));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task Deliver(DareCareDbContext db, AccountEmailService mail, FirebaseCarePush push,
        DateTime now, CancellationToken ct)
    {
        var recent = now.AddHours(-24);
        var candidates = await (from n in db.Notifications.AsNoTracking()
            join p in db.PatientNotificationPreferences.AsNoTracking() on n.RecipientUserId equals p.PatientUserId
            join u in db.Users.AsNoTracking() on n.RecipientUserId equals u.Id
            where u.IsActive && n.ReadAtUtc == null && n.CreatedAtUtc >= recent &&
                (n.NextDeliveryAttemptAtUtc == null || n.NextDeliveryAttemptAtUtc <= now) &&
                ((n.ReferenceType == "Conversation" && p.Messages) ||
                 (n.ReferenceType == "Post" && p.CareTips) ||
                 (n.ReferenceType == "Booking" && n.ReminderSlotId == null && p.BookingUpdates) ||
                 (n.ReminderSlotId != null && p.VisitReminders &&
                  db.Bookings.Any(b => b.Id == n.ReferenceId && b.AvailabilitySlotId == n.ReminderSlotId &&
                    b.Status == BookingStatus.Accepted && b.Slot.StartsAtUtc > now))) &&
                ((mail.IsConfigured && p.EmailEnabled && n.EmailDeliveredAtUtc == null && u.EmailConfirmed && u.Email != null) ||
                 (push.IsConfigured && p.PushEnabled && n.PushDeliveredAtUtc == null &&
                    db.PatientPushDevices.Any(d => d.PatientUserId == u.Id)))
            orderby n.NextDeliveryAttemptAtUtc, n.CreatedAtUtc, n.Id
            select new
            {
                n.Id, n.RecipientUserId, u.Email,
                EmailEligible = p.EmailEnabled && u.EmailConfirmed && n.EmailDeliveredAtUtc == null,
                PushEligible = p.PushEnabled && n.PushDeliveredAtUtc == null
            }).Take(25).ToListAsync(ct);

        foreach (var item in candidates)
        {
            var row = db.Notifications.Where(n => n.Id == item.Id);
            var leaseUntil = now.AddMinutes(5);
            if (await row.Where(n => n.NextDeliveryAttemptAtUtc == null || n.NextDeliveryAttemptAtUtc <= now)
                .ExecuteUpdateAsync(n => n.SetProperty(x => x.NextDeliveryAttemptAtUtc, leaseUntil), ct) != 1)
                continue;

            if (mail.IsConfigured && item.EmailEligible && item.Email is not null &&
                await TryDelivery(() => mail.SendCareAlertAsync(item.Email, ct), ct))
                await row.ExecuteUpdateAsync(n => n.SetProperty(x => x.EmailDeliveredAtUtc, now), ct);

            if (push.IsConfigured && item.PushEligible &&
                await TryDelivery(() => SendToDevices(db, push, item.RecipientUserId, item.Id, ct), ct))
                await row.ExecuteUpdateAsync(n => n.SetProperty(x => x.PushDeliveredAtUtc, now), ct);
        }
    }

    private static async Task SendToDevices(DareCareDbContext db, FirebaseCarePush push, Guid userId, Guid notificationId,
        CancellationToken ct)
    {
        var devices = await db.PatientPushDevices.AsNoTracking().Where(d => d.PatientUserId == userId)
            .Select(d => new { d.Id, d.Token }).ToListAsync(ct);
        foreach (var device in devices)
        {
            if (!await push.SendAsync(device.Token, notificationId, ct))
                await db.PatientPushDevices.Where(d => d.Id == device.Id && d.PatientUserId == userId)
                    .ExecuteDeleteAsync(ct);
        }
    }

    private async Task<bool> TryDelivery(Func<Task> send, CancellationToken ct)
    {
        try { await send(); return true; }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Patient notification delivery will retry ({ErrorType}).", ex.GetType().Name);
            return false;
        }
    }
}
