using DareCare.Domain;
using DareCare.Infrastructure.Identity;
using DareCare.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace DareCare.Api.Security;

public enum AccountDeletionResult
{
    Deleted,
    NotPatient,
    ActiveBookings,
    Failed
}

// In-app account deletion (App Store 5.1.1(v), Google Play account deletion policy).
// Personal data is erased; bookings, prescriptions, orders and reviews stay for legal and
// provider records, but they now point to an anonymous user that can never sign in again.
public sealed class AccountDeletionService(UserManager<ApplicationUser> users, DareCareDbContext db)
{
    public const string DeletedName = "حساب محذوف";

    private static readonly BookingStatus[] OpenBookings =
        [BookingStatus.Pending, BookingStatus.Accepted, BookingStatus.InProgress];

    public async Task<AccountDeletionResult> DeletePatientAsync(ApplicationUser user, CancellationToken ct)
    {
        var roles = await users.GetRolesAsync(user);
        if (roles.Count != 1 || !roles.Contains(AppRoles.Patient)) return AccountDeletionResult.NotPatient;
        // A nurse may already be on the way: the patient cancels open visits first.
        if (await db.Bookings.AnyAsync(b => b.PatientUserId == user.Id && OpenBookings.Contains(b.Status), ct))
            return AccountDeletionResult.ActiveBookings;

        var id = user.Id;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        db.PatientAddresses.RemoveRange(await db.PatientAddresses.Where(x => x.PatientUserId == id).ToListAsync(ct));
        db.PatientFamilyMembers.RemoveRange(await db.PatientFamilyMembers.Where(x => x.PatientUserId == id).ToListAsync(ct));
        db.PatientNotificationPreferences.RemoveRange(
            await db.PatientNotificationPreferences.Where(x => x.PatientUserId == id).ToListAsync(ct));
        db.PatientPushDevices.RemoveRange(await db.PatientPushDevices.Where(x => x.PatientUserId == id).ToListAsync(ct));
        db.FavoriteNurses.RemoveRange(await db.FavoriteNurses.Where(x => x.PatientUserId == id).ToListAsync(ct));
        db.Notifications.RemoveRange(await db.Notifications.Where(x => x.RecipientUserId == id).ToListAsync(ct));
        db.RefreshSessions.RemoveRange(await db.RefreshSessions.Where(x => x.UserId == id).ToListAsync(ct));
        db.UserLogins.RemoveRange(await db.UserLogins.Where(x => x.UserId == id).ToListAsync(ct));
        db.UserTokens.RemoveRange(await db.UserTokens.Where(x => x.UserId == id).ToListAsync(ct));

        foreach (var profile in await db.Patients.Where(x => x.UserId == id).ToListAsync(ct))
        {
            profile.City = null;
            profile.DefaultAddress = null;
            profile.EmergencyContactName = null;
            profile.EmergencyContactPhone = null;
        }
        await db.SaveChangesAsync(ct);

        // A reserved .invalid address keeps the unique email/user name indexes satisfied
        // and frees the real address for a future sign-up.
        var alias = $"deleted-{id:N}@deleted.invalid";
        user.Email = alias;
        user.NormalizedEmail = users.NormalizeEmail(alias);
        user.UserName = alias;
        user.NormalizedUserName = users.NormalizeName(alias);
        user.EmailConfirmed = false;
        user.FullName = DeletedName;
        user.PhoneNumber = null;
        user.PhoneNumberConfirmed = false;
        user.PasswordHash = null;
        user.TwoFactorEnabled = false;
        user.IsActive = false;
        user.LockoutEnabled = true;
        user.LockoutEnd = DateTimeOffset.MaxValue;
        user.TokenVersion++; // Every access token already issued stops working at once.
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        var updated = await users.UpdateAsync(user);
        if (!updated.Succeeded) return AccountDeletionResult.Failed;

        await transaction.CommitAsync(ct);
        return AccountDeletionResult.Deleted;
    }
}
