using System.Security.Claims;
using DareCare.Api.Controllers;
using DareCare.Api.Security;
using DareCare.Api.Services;
using DareCare.Application.Contracts;
using DareCare.Domain;
using DareCare.Infrastructure.Identity;
using DareCare.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DareCare.Api.Tests;

public sealed class PharmacyInvitationTests
{
    [Fact]
    public async Task InvitationStoresTheGeneratedAccountIdInThePharmacyProfile()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<DareCareDbContext>(options => options.UseSqlite(connection));
        services.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<DareCareDbContext>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DareCareDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        await db.Database.EnsureCreatedAsync();
        Assert.True((await roles.CreateAsync(new IdentityRole<Guid>(AppRoles.Pharmacy))).Succeeded);
        var admin = new ApplicationUser { UserName = "admin@example.test", FullName = "Synthetic Admin" };
        Assert.True((await users.CreateAsync(admin)).Succeeded);

        var email = new RecordingEmail();
        var controller = new AdminController(db, users, null!, email, NullLogger<AdminController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", admin.Id.ToString())], "Test"))
                }
            }
        };

        var result = await controller.CreatePharmacy(new CreatePharmacyRequest
        {
            Email = "pharmacy@example.test", ContactName = "Synthetic Pharmacist",
            PhoneNumber = "+201099991111", BusinessName = "Synthetic Pharmacy",
            LicenseNumber = "TEST-QA", City = "Mansoura", Address = "Synthetic address"
        }, CancellationToken.None);

        Assert.IsType<CreatedAtActionResult>(result);
        var pharmacy = await db.Pharmacies.AsNoTracking().SingleAsync();
        var account = await users.FindByEmailAsync("pharmacy@example.test");
        Assert.NotNull(account);
        Assert.NotEqual(Guid.Empty, pharmacy.UserId);
        Assert.Equal(account.Id, pharmacy.UserId);
        Assert.Equal(account.Id, email.InvitedAccountId);
    }

    private sealed class RecordingEmail : IAccountEmailService
    {
        public bool IsConfigured => true;
        public Guid InvitedAccountId { get; private set; }

        public Task SendPasswordResetAsync(ApplicationUser user, CancellationToken ct)
        {
            InvitedAccountId = user.Id;
            return Task.CompletedTask;
        }

        public Task SendVerificationAsync(ApplicationUser user, CancellationToken ct) => throw new NotSupportedException();
        public Task SendOtpAsync(ApplicationUser user, string code, EmailOtpPurpose purpose, int lifetimeMinutes,
            CancellationToken ct) => throw new NotSupportedException();
    }
}
