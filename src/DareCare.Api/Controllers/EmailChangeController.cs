using System.Net.Mail;
using DareCare.Api.Security;
using DareCare.Api.Services;
using DareCare.Application.Contracts;
using DareCare.Infrastructure.Identity;
using DareCare.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace DareCare.Api.Controllers;

[ApiController]
[Route("api/v1/auth/email-change")]
[Authorize]
[EnableRateLimiting("auth")]
public sealed class EmailChangeController(UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn,
    DareCareDbContext db, EmailOtpService otp, JwtTokenService tokens, IAccountEmailService emails, ILogger<EmailChangeController> logger)
    : ControllerBase
{
    [HttpPost("request")]
    public async Task<IActionResult> RequestChange([FromBody] RequestEmailChange input, CancellationToken ct)
    {
        if (!emails.IsConfigured) return EmailUnavailable();
        var user = await users.FindByIdAsync(User.CurrentUserId().ToString());
        if (user is null) return Unauthorized();
        var email = input.NewEmail.Trim().ToLowerInvariant();
        if (!MailAddress.TryCreate(email, out var address) || address.Address != email ||
            string.Equals(user.Email, email, StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Provide a different valid email address." });
        var credentials = await signIn.CheckPasswordSignInAsync(user, input.CurrentPassword, lockoutOnFailure: true);
        if (!credentials.Succeeded) return BadRequest(new { message = "Current password is incorrect or account is locked." });
        if (await users.FindByEmailAsync(email) is not null || await users.FindByNameAsync(email) is not null)
            return Conflict(new { message = "That address is unavailable." });

        try
        {
            if (!await otp.SendEmailChangeAsync(user, email, ct))
                return StatusCode(429, new { message = "Wait one minute before requesting another code." });
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is SmtpException or InvalidOperationException)
        {
            logger.LogWarning("Email change verification delivery failed ({ErrorType}).", ex.GetType().Name);
            return EmailUnavailable();
        }

        return Accepted(new { message = "Enter the verification code sent to your new email address." });
    }

    [HttpPost("confirm")]
    public async Task<IActionResult> Confirm([FromBody] ConfirmEmailChange input, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(User.CurrentUserId().ToString());
        if (user is null) return Unauthorized();
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var target = await otp.TryConsumeEmailChangeAsync(user, input.Code, ct);
            if (target is null)
            {
                // Persist failed verification attempts as well as successful consumption.
                await tx.CommitAsync(ct);
                return BadRequest(new { message = "Invalid or expired verification code." });
            }
            if (await users.FindByEmailAsync(target) is not null || await users.FindByNameAsync(target) is not null)
                return Conflict(new { message = "That address is unavailable." });

            var identityToken = await users.GenerateChangeEmailTokenAsync(user, target);
            user.TokenVersion++;
            var changed = await users.ChangeEmailAsync(user, target, identityToken);
            if (!changed.Succeeded) return Conflict(new { message = "The account changed. Request a new code." });
            var renamed = await users.SetUserNameAsync(user, target);
            if (!renamed.Succeeded) return Conflict(new { message = "Could not reserve that address. Request a new code." });
            await tokens.RevokeAllAsync(user.Id, ct);
            var session = await tokens.IssueAsync(user, ct);
            await tx.CommitAsync(ct);
            return Ok(new { user.Id, user.Email, user.FullName, user.PhoneNumber, user.EmailConfirmed, session });
        }
        catch (DbUpdateException ex) when (DbConflict.IsUniqueViolation(ex) || DbConflict.IsRetryableWriteConflict(ex))
        {
            return Conflict(new { message = "The account changed concurrently. Try again." });
        }
    }

    private ObjectResult EmailUnavailable() =>
        StatusCode(503, new { message = "Email verification delivery is unavailable." });
}
