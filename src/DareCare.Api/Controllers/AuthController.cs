using System.Text;
using DareCare.Api.Security;
using DareCare.Api.Services;
using DareCare.Application.Contracts;
using DareCare.Domain;
using DareCare.Domain.Entities;
using DareCare.Infrastructure.Identity;
using DareCare.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace DareCare.Api.Controllers;

[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    DareCareDbContext db,
    JwtTokenService tokens,
    IAccountEmailService emails,
    EmailOtpService otp,
    AuthenticatorService authenticator,
    IGoogleIdentityVerifier google,
    GoogleAccountService googleAccounts,
    IAppleIdentityVerifier apple,
    IAppleTokenRevoker appleRevoker,
    AccountDeletionService deletion,
    IConfiguration config,
    ILogger<AuthController> logger) : ControllerBase
{
    private bool RequireEmailConfirmation =>
        config.GetValue<bool?>("Auth:RequireConfirmedEmail") ?? true;

    [HttpPost("register/patient")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> RegisterPatient([FromBody] RegisterPatientRequest input, CancellationToken ct)
    {
        if (RequireEmailConfirmation && !emails.IsConfigured) return EmailUnavailable();
        var user = NewUser(input.Email, input.FullName, input.PhoneNumber);
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var result = await userManager.CreateAsync(user, input.Password);
            if (!result.Succeeded) return BadRequest(new { errors = result.Errors.Select(x => x.Description) });
            var assigned = await userManager.AddToRoleAsync(user, AppRoles.Patient);
            if (!assigned.Succeeded) return Problem("Unable to create account role.", statusCode: 500);
            db.Patients.Add(new PatientProfile { UserId = user.Id });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        await SendVerificationIfConfiguredAsync(user, input.UseEmailOtp, ct);
        return RequireEmailConfirmation
            ? Accepted(new { message = "Check your email to verify your account before signing in." })
            : Ok(await tokens.IssueAsync(user, ct));
    }

    [HttpPost("register/nurse")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> RegisterNurse([FromBody] RegisterNurseRequest input, CancellationToken ct)
    {
        if (RequireEmailConfirmation && !emails.IsConfigured) return EmailUnavailable();
        var license = input.LicenseNumber.Trim();
        if (await db.Nurses.AnyAsync(n => n.LicenseNumber == license, ct))
            return Conflict(new { message = "License number is already registered." });
        var user = NewUser(input.Email, input.FullName, input.PhoneNumber);
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var result = await userManager.CreateAsync(user, input.Password);
            if (!result.Succeeded) return BadRequest(new { errors = result.Errors.Select(x => x.Description) });
            var assigned = await userManager.AddToRoleAsync(user, AppRoles.Nurse);
            if (!assigned.Succeeded) return Problem("Unable to create account role.", statusCode: 500);
            db.Nurses.Add(new NurseProfile
            {
                UserId = user.Id, LicenseNumber = license,
                YearsOfExperience = input.YearsOfExperience, IsApproved = false
            });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException ex) when (DbConflict.IsUniqueViolation(ex))
            {
                return Conflict(new { message = "License number is already registered." });
            }
            await tx.CommitAsync(ct);
        }
        await SendVerificationIfConfiguredAsync(user, input.UseEmailOtp, ct);
        return RequireEmailConfirmation
            ? Accepted(new { message = "Verify your email. Your nursing license must also be approved before receiving bookings." })
            : Ok(await tokens.IssueAsync(user, ct));
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<AuthenticatorChallengeResponse>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Login([FromBody] LoginRequest input, CancellationToken ct)
    {
        var user = await userManager.FindByEmailAsync(input.Email.Trim());
        if (user is null || !user.IsActive || user.IsPendingInvitation)
            return Unauthorized(new { message = "Invalid credentials." });

        var signIn = await signInManager.CheckPasswordSignInAsync(user, input.Password, lockoutOnFailure: true);
        if (!signIn.Succeeded) return Unauthorized(new { message = "Invalid credentials." });
        return await CompleteFirstFactorAsync(user, ct);
    }

    [HttpGet("google/config")]
    [AllowAnonymous]
    [ProducesResponseType<GoogleSignInConfigResponse>(StatusCodes.Status200OK)]
    public IActionResult GoogleConfig() => Ok(new GoogleSignInConfigResponse(google.WebClientId));

    [HttpPost("google")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<AuthenticatorChallengeResponse>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> GoogleSignIn([FromBody] GoogleSignInRequest input, CancellationToken ct)
    {
        if (!google.IsConfigured)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Google sign-in is not configured." });
        var identity = await google.VerifyAsync(input.IdToken);
        if (identity is null) return Unauthorized(new { message = "Invalid Google credential." });

        var (user, linkRequired) = await googleAccounts.FindOrCreatePatientAsync(identity, ct);
        if (linkRequired)
            return Conflict(new { code = "google_link_required", message = "Sign in to your DareCare account and link Google from account security." });
        if (user is not { IsActive: true, IsPendingInvitation: false } ||
            !await googleAccounts.IsPatientAsync(user) || await userManager.IsLockedOutAsync(user))
            return Unauthorized(new { message = "Google sign-in is unavailable for this account." });
        return await CompleteFirstFactorAsync(user, ct);
    }

    [HttpPost("google/link")]
    [Authorize(Roles = AppRoles.Patient)]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> LinkGoogle([FromBody] GoogleLinkRequest input)
    {
        if (!google.IsConfigured)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Google sign-in is not configured." });
        var user = await userManager.FindByIdAsync(User.CurrentUserId().ToString());
        if (user is not { IsActive: true, IsPendingInvitation: false } ||
            !(await signInManager.CheckPasswordSignInAsync(user, input.CurrentPassword, lockoutOnFailure: true)).Succeeded)
            return Unauthorized(new { message = "Invalid credentials." });
        var identity = await google.VerifyAsync(input.IdToken);
        if (identity is null) return Unauthorized(new { message = "Invalid Google credential." });
        return await googleAccounts.LinkAsync(user, identity)
            ? NoContent()
            : Conflict(new { message = "Use a Google account with the same verified email address." });
    }

    [HttpPost("google/unlink")]
    [Authorize(Roles = AppRoles.Patient)]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> UnlinkGoogle([FromBody] GoogleUnlinkRequest input)
    {
        var user = await userManager.FindByIdAsync(User.CurrentUserId().ToString());
        if (user is not { IsActive: true, IsPendingInvitation: false })
            return Unauthorized(new { message = "Invalid credentials." });
        // A Google-only account would be locked out. It can create a password through forgot-password first.
        if (!await userManager.HasPasswordAsync(user))
            return Conflict(new { code = "password_required", message = "Set a password before unlinking Google." });
        if (!(await signInManager.CheckPasswordSignInAsync(user, input.CurrentPassword, lockoutOnFailure: true)).Succeeded)
            return Unauthorized(new { message = "Invalid credentials." });
        return await googleAccounts.UnlinkAsync(user)
            ? NoContent()
            : Problem("Could not unlink Google.", statusCode: 500);
    }

    [HttpPost("apple")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<AuthenticatorChallengeResponse>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> AppleSignIn([FromBody] AppleSignInRequest input, CancellationToken ct)
    {
        if (!apple.IsConfigured)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Apple sign-in is not configured." });
        var identity = await apple.VerifyAsync(input.IdentityToken, input.Nonce);
        if (identity is null) return Unauthorized(new { message = "Invalid Apple credential." });

        var (user, linkRequired) = await googleAccounts.FindOrCreatePatientAsync(
            GoogleAccountService.AppleProvider, identity.Subject, identity.Email, input.FullName, ct);
        if (linkRequired)
            return Conflict(new { code = "apple_link_required", message = "Sign in to your DareCare account and link Apple from account security." });
        if (user is not { IsActive: true, IsPendingInvitation: false } ||
            !await googleAccounts.IsPatientAsync(user) || await userManager.IsLockedOutAsync(user))
            return Unauthorized(new { message = "Apple sign-in is unavailable for this account." });
        return await CompleteFirstFactorAsync(user, ct);
    }

    [HttpPost("apple/link")]
    [Authorize(Roles = AppRoles.Patient)]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> LinkApple([FromBody] AppleLinkRequest input)
    {
        if (!apple.IsConfigured)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Apple sign-in is not configured." });
        var user = await userManager.FindByIdAsync(User.CurrentUserId().ToString());
        if (user is not { IsActive: true, IsPendingInvitation: false } ||
            !(await signInManager.CheckPasswordSignInAsync(user, input.CurrentPassword, lockoutOnFailure: true)).Succeeded)
            return Unauthorized(new { message = "Invalid credentials." });
        var identity = await apple.VerifyAsync(input.IdentityToken, input.Nonce);
        if (identity is null) return Unauthorized(new { message = "Invalid Apple credential." });
        return await googleAccounts.LinkAsync(user, GoogleAccountService.AppleProvider, identity.Subject, identity.Email, requireSameEmail: false)
            ? NoContent()
            : Conflict(new { message = "This Apple ID is linked to another account." });
    }

    [HttpPost("apple/unlink")]
    [Authorize(Roles = AppRoles.Patient)]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> UnlinkApple([FromBody] AppleUnlinkRequest input)
    {
        var user = await userManager.FindByIdAsync(User.CurrentUserId().ToString());
        if (user is not { IsActive: true, IsPendingInvitation: false })
            return Unauthorized(new { message = "Invalid credentials." });
        // An Apple-only account would be locked out. It can create a password through forgot-password first.
        if (!await userManager.HasPasswordAsync(user))
            return Conflict(new { code = "password_required", message = "Set a password before unlinking Apple." });
        if (!(await signInManager.CheckPasswordSignInAsync(user, input.CurrentPassword, lockoutOnFailure: true)).Succeeded)
            return Unauthorized(new { message = "Invalid credentials." });
        return await googleAccounts.UnlinkAsync(user, GoogleAccountService.AppleProvider)
            ? NoContent()
            : Problem("Could not unlink Apple.", statusCode: 500);
    }

    [HttpGet("sign-in-methods")]
    [Authorize]
    [ProducesResponseType<SignInMethodsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SignInMethods()
    {
        var user = await userManager.FindByIdAsync(User.CurrentUserId().ToString());
        return user is null ? Unauthorized() : Ok(new SignInMethodsResponse(
            await userManager.HasPasswordAsync(user), google.IsConfigured,
            await googleAccounts.IsLinkedAsync(user), user.TwoFactorEnabled,
            apple.IsConfigured, await googleAccounts.IsLinkedAsync(user, GoogleAccountService.AppleProvider)));
    }

    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Refresh([FromBody] RefreshRequest input, CancellationToken ct)
    {
        var result = await tokens.RotateAsync(input.RefreshToken, ct);
        return result is null ? Unauthorized(new { message = "Invalid or expired refresh token." }) : Ok(result);
    }

    [HttpPost("logout")]
    [Authorize]
    public async Task<IActionResult> Logout([FromBody] RefreshRequest input, CancellationToken ct)
    {
        await tokens.RevokeDeviceAsync(User.CurrentUserId(), input.RefreshToken, ct);
        return NoContent();
    }

    [HttpPost("logout-all")]
    [Authorize]
    public async Task<IActionResult> LogoutAll(CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(User.CurrentUserId().ToString());
        if (user is null) return Unauthorized();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        user.TokenVersion++;
        var updated = await userManager.UpdateAsync(user);
        if (!updated.Succeeded) return Problem("Could not end sessions.", statusCode: 500);
        await tokens.RevokeAllAsync(user.Id, ct);
        await tx.CommitAsync(ct);
        return NoContent();
    }

    [HttpPost("change-password")]
    [Authorize]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest input, CancellationToken ct)
    {
        if (input.CurrentPassword == input.NewPassword)
            return BadRequest(new { message = "New password must be different from the current password." });
        var user = await userManager.FindByIdAsync(User.CurrentUserId().ToString());
        if (user is null) return Unauthorized();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var changed = await userManager.ChangePasswordAsync(user, input.CurrentPassword, input.NewPassword);
        if (!changed.Succeeded) return BadRequest(new { errors = changed.Errors.Select(e => e.Description) });
        user.TokenVersion++;
        var updated = await userManager.UpdateAsync(user);
        if (!updated.Succeeded) return Problem("Could not update account.", statusCode: 500);
        await tokens.RevokeAllAsync(user.Id, ct);
        await tx.CommitAsync(ct);
        return NoContent(); // Every existing access/refresh token is now invalid; sign in again.
    }

    [HttpPost("delete-account")]
    [Authorize(Roles = AppRoles.Patient)]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> DeleteAccount([FromBody] DeleteAccountRequest input, CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(User.CurrentUserId().ToString());
        if (user is not { IsActive: true, IsPendingInvitation: false })
            return Unauthorized(new { message = "Invalid credentials." });

        if (await userManager.HasPasswordAsync(user))
        {
            if (string.IsNullOrEmpty(input.CurrentPassword) ||
                !(await signInManager.CheckPasswordSignInAsync(user, input.CurrentPassword, lockoutOnFailure: true)).Succeeded)
                return Unauthorized(new { message = "Invalid credentials." });
        }
        else
        {
            // Account without a password: a fresh Google or Apple credential for the linked subject proves it is the owner.
            ApplicationUser? linked = null;
            if (!string.IsNullOrEmpty(input.GoogleIdToken) && await google.VerifyAsync(input.GoogleIdToken) is { } g)
                linked = await userManager.FindByLoginAsync(GoogleAccountService.Provider, g.Subject);
            else if (!string.IsNullOrEmpty(input.AppleIdentityToken) &&
                     await apple.VerifyAsync(input.AppleIdentityToken, input.AppleNonce) is { } a)
                linked = await userManager.FindByLoginAsync(GoogleAccountService.AppleProvider, a.Subject);
            if (linked?.Id != user.Id)
                return Unauthorized(new { code = "reauth_required", message = "Confirm with Google or Apple to delete this account." });
        }

        var hadApple = await googleAccounts.IsLinkedAsync(user, GoogleAccountService.AppleProvider);
        var result = await deletion.DeletePatientAsync(user, ct);
        // Apple requires its tokens to be revoked on deletion. Best effort: the account is already gone.
        if (result == AccountDeletionResult.Deleted && hadApple && !string.IsNullOrEmpty(input.AppleAuthorizationCode) &&
            !await appleRevoker.RevokeAsync(input.AppleAuthorizationCode, ct))
            logger.LogWarning("Deleted an Apple-linked account without revoking its Apple tokens.");

        return result switch
        {
            AccountDeletionResult.Deleted => NoContent(),
            AccountDeletionResult.ActiveBookings => Conflict(new
            {
                code = "active_bookings",
                message = "Cancel or finish your open visits before deleting the account."
            }),
            AccountDeletionResult.NotPatient => Forbid(),
            _ => Problem("Could not delete the account.", statusCode: 500)
        };
    }

    [HttpGet("me")]
    [Authorize]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var id = User.CurrentUserId();
        var user = await db.Users.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { x.Id, x.Email, x.FullName, x.PhoneNumber,
                x.EmailConfirmed, x.RegisteredAtUtc, x.IsActive, x.TwoFactorEnabled }).SingleOrDefaultAsync(ct);
        if (user is null) return Unauthorized();
        var roles = await userManager.GetRolesAsync((await userManager.FindByIdAsync(id.ToString()))!);
        var nurseApproved = roles.Contains(AppRoles.Nurse)
            ? await db.Nurses.Where(n => n.UserId == id).Select(n => (bool?)n.IsApproved).FirstOrDefaultAsync(ct) : null;
        var pharmacyApproved = roles.Contains(AppRoles.Pharmacy)
            ? await db.Pharmacies.Where(p => p.UserId == id).Select(p => (bool?)p.IsApproved).FirstOrDefaultAsync(ct) : null;
        return Ok(new { user.Id, user.Email, user.FullName, user.PhoneNumber,
            user.EmailConfirmed, user.RegisteredAtUtc, user.IsActive, user.TwoFactorEnabled, roles,
            nurseApproved, pharmacyApproved });
    }

    [HttpPut("me")]
    [Authorize]
    public async Task<IActionResult> UpdateMe([FromBody] UpdateAccountRequest input)
    {
        var user = await userManager.FindByIdAsync(User.CurrentUserId().ToString());
        if (user is null) return Unauthorized();
        user.FullName = input.FullName.Trim();
        user.PhoneNumber = input.PhoneNumber.Trim();
        var result = await userManager.UpdateAsync(user);
        if (!result.Succeeded) return BadRequest(new { errors = result.Errors.Select(e => e.Description) });
        return Ok(new { user.Id, user.Email, user.FullName, user.PhoneNumber });
    }

    [HttpPost("resend-verification")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ResendVerification([FromBody] EmailRequest input, CancellationToken ct)
    {
        if (!emails.IsConfigured) return EmailUnavailable();
        var user = await userManager.FindByEmailAsync(input.Email.Trim());
        if (user is { IsActive: true, EmailConfirmed: false, IsPendingInvitation: false })
            await SendVerificationIfConfiguredAsync(user, input.UseEmailOtp, ct);
        return Accepted(new { message = "If this account needs verification, an email will be sent." });
    }

    [HttpPost("verify-email")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> VerifyEmail([FromBody] EmailTokenRequest input, CancellationToken ct)
    {
        var supplied = input.Code.Trim();
        var useOtp = EmailOtpService.IsCode(supplied);
        var code = "";
        if (!useOtp && !TryDecodeCode(supplied, out code))
            return BadRequest(new { message = "Invalid verification code." });
        var user = await userManager.FindByEmailAsync(input.Email.Trim());
        if (user is not { IsActive: true, IsPendingInvitation: false })
            return BadRequest(new { message = "Invalid verification code." });
        if (user.EmailConfirmed) return useOtp
            ? BadRequest(new { message = "Invalid or expired verification code." })
            : Ok(new { message = "Email is already verified." });

        await using var tx = useOtp ? await db.Database.BeginTransactionAsync(ct) : null;
        if (useOtp)
        {
            if (!await otp.TryConsumeAsync(user, EmailOtpPurpose.VerifyEmail, supplied, ct))
            {
                await tx!.CommitAsync(ct); // Keep any failed attempt recorded by the OTP service.
                return BadRequest(new { message = "Invalid or expired verification code." });
            }
            code = await userManager.GenerateEmailConfirmationTokenAsync(user);
        }
        var result = await userManager.ConfirmEmailAsync(user, code);
        if (!result.Succeeded) return BadRequest(new { message = "Invalid or expired verification code." });
        if (tx is not null) await tx.CommitAsync(ct);
        return Ok(new { message = "Email verified. You can now sign in." });
    }

    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ForgotPassword([FromBody] EmailRequest input, CancellationToken ct)
    {
        if (!emails.IsConfigured) return EmailUnavailable();
        var user = await userManager.FindByEmailAsync(input.Email.Trim());
        if (user is not null && (user.IsActive || user.IsPendingInvitation))
            await TrySendAsync(() => input.UseEmailOtp
                ? otp.SendAsync(user, EmailOtpPurpose.ResetPassword, ct)
                : emails.SendPasswordResetAsync(user, ct), user.Id);
        return Accepted(new { message = "If the account exists, password reset instructions will be emailed." });
    }

    [HttpPost("reset-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest input, CancellationToken ct)
    {
        var supplied = input.Code.Trim();
        var useOtp = EmailOtpService.IsCode(supplied);
        var code = "";
        if (!useOtp && !TryDecodeCode(supplied, out code))
            return BadRequest(new { message = "Invalid or expired reset code." });
        var user = await userManager.FindByEmailAsync(input.Email.Trim());
        if (user is null || (!user.IsActive && !user.IsPendingInvitation))
            return BadRequest(new { message = "Invalid or expired reset code." });

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (useOtp)
        {
            if (!await otp.TryConsumeAsync(user, EmailOtpPurpose.ResetPassword, supplied, ct))
            {
                await tx.CommitAsync(ct);
                return BadRequest(new { message = "Invalid or expired reset code." });
            }
            code = await userManager.GeneratePasswordResetTokenAsync(user);
        }
        var result = await userManager.ResetPasswordAsync(user, code, input.NewPassword);
        if (!result.Succeeded) return BadRequest(new { message = "Invalid reset code or password does not meet the policy." });
        if (user.IsPendingInvitation)
        {
            // Email invitation token possession proves mailbox ownership for this invited account.
            user.IsActive = true;
            user.IsPendingInvitation = false;
            user.EmailConfirmed = true;
        }
        user.TokenVersion++;
        var updated = await userManager.UpdateAsync(user);
        if (!updated.Succeeded) return Problem("Could not finish password reset.", statusCode: 500);
        await tokens.RevokeAllAsync(user.Id, ct);
        await tx.CommitAsync(ct);
        return Ok(new { message = "Password updated. Sign in with the new password." });
    }

    private ApplicationUser NewUser(string email, string name, string phone) => new()
    {
        Email = email.Trim().ToLowerInvariant(),
        UserName = email.Trim().ToLowerInvariant(),
        FullName = name.Trim(),
        PhoneNumber = phone.Trim()
    };

    private async Task<IActionResult> CompleteFirstFactorAsync(ApplicationUser user, CancellationToken ct)
    {
        if (RequireEmailConfirmation && !user.EmailConfirmed)
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "Confirm your email before signing in." });
        if (!user.TwoFactorEnabled) return Ok(await tokens.IssueAsync(user, ct));
        var challenge = await authenticator.StartLoginAsync(user, ct);
        return challenge is null
            ? Conflict(new { message = "Another sign-in is in progress. Please try again." })
            : Accepted(challenge);
    }

    private async Task SendVerificationIfConfiguredAsync(ApplicationUser user, bool useOtp, CancellationToken ct)
    {
        if (emails.IsConfigured)
            await TrySendAsync(() => useOtp
                ? otp.SendAsync(user, EmailOtpPurpose.VerifyEmail, ct)
                : emails.SendVerificationAsync(user, ct), user.Id);
    }

    private async Task TrySendAsync(Func<Task> send, Guid userId)
    {
        try { await send(); }
        catch (Exception ex) { logger.LogError(ex, "Account email delivery failed for user id {UserId}.", userId); }
    }

    private ObjectResult EmailUnavailable() => StatusCode(StatusCodes.Status503ServiceUnavailable,
        new { message = "Account email delivery is not configured. Ask the administrator to set SMTP settings." });

    private static bool TryDecodeCode(string encoded, out string code)
    {
        try
        {
            code = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(encoded));
            return code.Length > 0;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            code = string.Empty;
            return false;
        }
    }
}
