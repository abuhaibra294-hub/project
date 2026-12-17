using DareCare.Api.Security;
using DareCare.Domain;
using DareCare.Domain.Entities;
using DareCare.Infrastructure.Identity;
using DareCare.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DareCare.Api.Tests;

public sealed class AccountDeletionTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    [Fact]
    public async Task DeletePatient_ErasesPersonalDataKeepsRecordsAndFreesEmail()
    {
        await using var fx = await Fixture.CreateAsync();
        var patient = await fx.NewPatientAsync("leaving@gmail.com");
        var id = patient.Id;
        Assert.True((await fx.Users.AddLoginAsync(patient, new UserLoginInfo("Google", "subject-1", "Google"))).Succeeded);
        fx.Db.PatientAddresses.Add(new PatientAddress { PatientUserId = id, Label = "Home", City = "Cairo", FullAddress = "Synthetic street" });
        fx.Db.PatientFamilyMembers.Add(new PatientFamilyMember { PatientUserId = id, FullName = "Synthetic parent", Relationship = "Parent" });
        fx.Db.PatientPushDevices.Add(new PatientPushDevice { PatientUserId = id, Token = "t", TokenHash = "h", Platform = "ios" });
        fx.Db.Notifications.Add(new UserNotification { RecipientUserId = id, Title = "Hi", Message = "Synthetic" });
        fx.Db.RefreshSessions.Add(new RefreshSession { UserId = id, TokenHash = "hash", ExpiresAtUtc = DateTime.UtcNow.AddDays(1) });
        var completed = await fx.NewBookingAsync(id);
        completed.TransitionTo(BookingStatus.Accepted);
        completed.TransitionTo(BookingStatus.InProgress);
        completed.TransitionTo(BookingStatus.Completed);
        await fx.Db.SaveChangesAsync(Ct);
        var versionBefore = patient.TokenVersion;

        Assert.Equal(AccountDeletionResult.Deleted, await fx.Deletion.DeletePatientAsync(patient, Ct));

        fx.Db.ChangeTracker.Clear();
        var gone = await fx.Db.Users.SingleAsync(u => u.Id == id, Ct);
        Assert.Equal(AccountDeletionService.DeletedName, gone.FullName);
        Assert.EndsWith("@deleted.invalid", gone.Email);
        Assert.Null(gone.PhoneNumber);
        Assert.Null(gone.PasswordHash);
        Assert.False(gone.IsActive);
        Assert.True(gone.TokenVersion > versionBefore);
        Assert.False(await fx.Db.PatientAddresses.AnyAsync(x => x.PatientUserId == id, Ct));
        Assert.False(await fx.Db.PatientFamilyMembers.AnyAsync(x => x.PatientUserId == id, Ct));
        Assert.False(await fx.Db.PatientPushDevices.AnyAsync(x => x.PatientUserId == id, Ct));
        Assert.False(await fx.Db.Notifications.AnyAsync(x => x.RecipientUserId == id, Ct));
        Assert.False(await fx.Db.RefreshSessions.AnyAsync(x => x.UserId == id, Ct));
        Assert.False(await fx.Db.UserLogins.AnyAsync(x => x.UserId == id, Ct));
        Assert.Null(await fx.Users.FindByLoginAsync("Google", "subject-1"));
        // The visit record stays for the provider and for invoicing.
        Assert.True(await fx.Db.Bookings.AnyAsync(b => b.Id == completed.Id && b.PatientUserId == id, Ct));
        // The real address can sign up again.
        Assert.Null(await fx.Users.FindByEmailAsync("leaving@gmail.com"));
        Assert.True((await fx.Users.CreateAsync(Fixture.User("leaving@gmail.com"))).Succeeded);
    }

    [Fact]
    public async Task DeletePatient_RefusesOpenVisitsAndNonPatients()
    {
        await using var fx = await Fixture.CreateAsync();
        var patient = await fx.NewPatientAsync("busy@gmail.com");
        await fx.NewBookingAsync(patient.Id); // Pending
        Assert.Equal(AccountDeletionResult.ActiveBookings, await fx.Deletion.DeletePatientAsync(patient, Ct));
        Assert.True((await fx.Db.Users.SingleAsync(u => u.Id == patient.Id, Ct)).IsActive);

        var admin = Fixture.User("admin@gmail.com");
        Assert.True((await fx.Users.CreateAsync(admin)).Succeeded);
        Assert.True((await fx.Users.AddToRoleAsync(admin, AppRoles.Admin)).Succeeded);
        Assert.Equal(AccountDeletionResult.NotPatient, await fx.Deletion.DeletePatientAsync(admin, Ct));
    }

    internal sealed class Fixture : IAsyncDisposable
    {
        private SqliteConnection connection = null!;
        private ServiceProvider services = null!;
        private AsyncServiceScope scope;
        public DareCareDbContext Db { get; private set; } = null!;
        public UserManager<ApplicationUser> Users { get; private set; } = null!;
        public AccountDeletionService Deletion { get; private set; } = null!;

        public static ApplicationUser User(string email) => new()
        {
            Id = Guid.NewGuid(), Email = email, UserName = email, FullName = "Synthetic User",
            PhoneNumber = "+201000000000", EmailConfirmed = true
        };

        public static async Task<Fixture> CreateAsync()
        {
            var fx = new Fixture { connection = new SqliteConnection("Data Source=:memory:") };
            await fx.connection.OpenAsync(Ct);
            var container = new ServiceCollection();
            container.AddLogging();
            container.AddDbContext<DareCareDbContext>(options => options.UseSqlite(fx.connection));
            container.AddIdentityCore<ApplicationUser>(options => options.User.RequireUniqueEmail = true)
                .AddRoles<IdentityRole<Guid>>().AddEntityFrameworkStores<DareCareDbContext>();
            fx.services = container.BuildServiceProvider();
            fx.scope = fx.services.CreateAsyncScope();
            fx.Db = fx.scope.ServiceProvider.GetRequiredService<DareCareDbContext>();
            fx.Users = fx.scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await fx.Db.Database.EnsureCreatedAsync(Ct);
            var roles = fx.scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            foreach (var role in new[] { AppRoles.Patient, AppRoles.Admin })
                Assert.True((await roles.CreateAsync(new IdentityRole<Guid>(role))).Succeeded);
            fx.Deletion = new AccountDeletionService(fx.Users, fx.Db);
            return fx;
        }

        public async Task<ApplicationUser> NewPatientAsync(string email)
        {
            var user = User(email);
            Assert.True((await Users.CreateAsync(user, "Synthetic-Passw0rd!")).Succeeded);
            Assert.True((await Users.AddToRoleAsync(user, AppRoles.Patient)).Succeeded);
            Db.Patients.Add(new PatientProfile { UserId = user.Id, City = "Cairo", EmergencyContactPhone = "+201111111111" });
            await Db.SaveChangesAsync(Ct);
            return user;
        }

        public async Task<Booking> NewBookingAsync(Guid patientId)
        {
            var nurseUser = User($"nurse-{Guid.NewGuid():N}@test.local");
            Db.Users.Add(nurseUser);
            var nurse = new NurseProfile { UserId = nurseUser.Id, LicenseNumber = Guid.NewGuid().ToString("N"), IsApproved = true };
            var service = new CareService
            {
                Name = "Synthetic Service", Description = "Test only",
                RequiredSkill = new Skill { Name = $"Skill {Guid.NewGuid():N}" }, DurationMinutes = 60, BasePrice = 100m
            };
            var slot = new AvailabilitySlot
            {
                NurseProfileId = nurse.Id, StartsAtUtc = DateTime.UtcNow.AddDays(1), EndsAtUtc = DateTime.UtcNow.AddDays(1).AddHours(2)
            };
            Db.Nurses.Add(nurse);
            Db.CareServices.Add(service);
            Db.AvailabilitySlots.Add(slot);
            await Db.SaveChangesAsync(Ct);
            var booking = new Booking
            {
                PatientUserId = patientId, NurseProfileId = nurse.Id, CareServiceId = service.Id,
                AvailabilitySlotId = slot.Id, ServiceAddress = "Synthetic Address", PriceAtBooking = 100m
            };
            Db.Bookings.Add(booking);
            await Db.SaveChangesAsync(Ct);
            return booking;
        }

        public async ValueTask DisposeAsync()
        {
            await scope.DisposeAsync();
            await services.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
