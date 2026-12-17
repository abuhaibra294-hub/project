using System.Security.Claims;
using System.Text.Json;
using DareCare.Api.Controllers;
using DareCare.Api.Security;
using DareCare.Application.Contracts;
using DareCare.Domain;
using DareCare.Domain.Entities;
using DareCare.Infrastructure.Identity;
using DareCare.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DareCare.Api.Tests;

public sealed class PatientApiGapTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    [Fact]
    public async Task ConfirmedOrder_KeepsOwnedAddressSnapshot_AndExposesPrivateTimeline()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(Ct);
        await using var db = NewDb(connection);
        await db.Database.EnsureCreatedAsync(Ct);
        var (patient, stranger, pharmacist) = (NewUser("p@example.test"), NewUser("s@example.test"), NewUser("ph@example.test"));
        db.Users.AddRange(patient, stranger, pharmacist);
        var pharmacy = new PharmacyProfile { UserId = pharmacist.Id, BusinessName = "Synthetic Pharmacy",
            LicenseNumber = "GAP-1", City = "Cairo", Address = "Synthetic", IsApproved = true };
        var own = new PatientAddress { PatientUserId = patient.Id, Label = "Home", City = "Cairo",
            FullAddress = "Synthetic street 1", BuildingDetails = "Floor 2" };
        var foreign = new PatientAddress { PatientUserId = stranger.Id, Label = "Home", City = "Giza", FullAddress = "Private street" };
        var prescription = new Prescription { PatientUserId = patient.Id, PharmacyProfileId = pharmacy.Id,
            OriginalFileName = "a.pdf", ContentType = "application/pdf", StorageKey = "a.bin", FileSizeBytes = 8 };
        db.AddRange(pharmacy, own, foreign, prescription);
        await db.SaveChangesAsync(Ct);

        var asPharmacy = Orders(db, pharmacist.Id, AppRoles.Pharmacy);
        Assert.IsType<CreatedAtActionResult>(await asPharmacy.Quote(prescription.Id, new() { Amount = 285 }, Ct));
        var orderId = (await db.PharmacyOrders.SingleAsync(Ct)).Id;

        var asPatient = Orders(db, patient.Id, AppRoles.Patient);
        Assert.IsType<BadRequestObjectResult>(await asPatient.Confirm(orderId, new() { AddressId = foreign.Id }, Ct));
        Assert.Equal(PharmacyOrderStatus.Quoted, (await db.PharmacyOrders.SingleAsync(Ct)).Status);
        Assert.IsType<OkObjectResult>(await asPatient.Confirm(orderId, new() { AddressId = own.Id }, Ct));
        Assert.IsType<ConflictObjectResult>(await asPatient.Confirm(orderId, new() { AddressId = own.Id }, Ct));
        Assert.IsType<OkObjectResult>(await asPharmacy.Prepare(orderId, Ct));

        own.FullAddress = "Moved elsewhere";
        await db.SaveChangesAsync(Ct);
        var mine = Json(await asPatient.Mine(Ct))[0];
        Assert.Equal("Cairo - Synthetic street 1 - Floor 2", mine.GetProperty("DeliveryAddress").GetString());
        Assert.Equal("Synthetic Pharmacy", mine.GetProperty("Pharmacy").GetString());

        var steps = Json(await asPatient.Timeline(orderId, Ct)).EnumerateArray()
            .Select(step => step.GetProperty("Action").GetString());
        Assert.Equal(["order.quoted", "order.confirmed", "order.preparing"], steps);
        Assert.IsType<ForbidResult>(await Orders(db, stranger.Id, AppRoles.Patient).Timeline(orderId, Ct));
    }

    [Fact]
    public void Order_CanStillBeConfirmedWithoutAnAddress()
    {
        var order = new PharmacyOrder();
        order.TransitionTo(PharmacyOrderStatus.Confirmed);
        Assert.Null(order.DeliveryAddress);
        Assert.Throws<InvalidOperationException>(() => order.DeliverTo("Too late"));
    }

    [Fact]
    public async Task UnlinkingGoogle_RemovesOnlyTheGoogleLogin_AndCanBeRepeated()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(Ct);
        var container = new ServiceCollection();
        container.AddLogging();
        container.AddDbContext<DareCareDbContext>(options => options.UseSqlite(connection));
        container.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<DareCareDbContext>();
        await using var services = container.BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DareCareDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        await db.Database.EnsureCreatedAsync(Ct);
        await scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>()
            .CreateAsync(new IdentityRole<Guid>(AppRoles.Patient));
        var user = NewUser("link@gmail.com");
        Assert.True((await users.CreateAsync(user)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, AppRoles.Patient)).Succeeded);

        var google = new GoogleAccountService(users, db);
        var identity = new GoogleIdentity("subject", user.Email!, null);
        Assert.False(await google.IsLinkedAsync(user));
        Assert.True(await google.LinkAsync(user, identity));
        Assert.True(await google.IsLinkedAsync(user));
        Assert.True(await google.UnlinkAsync(user));
        Assert.True(await google.UnlinkAsync(user));
        Assert.False(await google.IsLinkedAsync(user));
        Assert.True((await google.FindOrCreatePatientAsync(identity, Ct)).LinkRequired);
    }

    [Fact]
    public async Task SqliteUpgrade_AddsDeliveryAddressOnce_ToAnExistingDatabase()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(Ct);
        await using var db = NewDb(connection);
        await db.Database.EnsureCreatedAsync(Ct);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"PharmacyOrders\" DROP COLUMN \"DeliveryAddress\"", Ct);
        await SqlitePatientApiSchema.InitializeAsync(db, Ct);
        await SqlitePatientApiSchema.InitializeAsync(db, Ct);
        Assert.Empty(await db.PharmacyOrders.Select(o => o.DeliveryAddress).ToListAsync(Ct));
    }

    private static DareCareDbContext NewDb(SqliteConnection connection) =>
        new(new DbContextOptionsBuilder<DareCareDbContext>().UseSqlite(connection).Options);

    private static ApplicationUser NewUser(string email) => new()
    {
        Id = Guid.NewGuid(), Email = email, UserName = email, FullName = "Synthetic User", EmailConfirmed = true
    };

    private static PharmacyOrdersController Orders(DareCareDbContext db, Guid userId, string role) => new(db)
    {
        ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("sub", userId.ToString()), new Claim(ClaimTypes.Role, role)], "TestAuth")) } }
    };

    private static JsonElement Json(IActionResult result) =>
        JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(result).Value);
}
