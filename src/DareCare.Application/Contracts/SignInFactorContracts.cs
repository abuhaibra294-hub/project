using System.ComponentModel.DataAnnotations;

namespace DareCare.Application.Contracts;

public sealed class GoogleSignInRequest
{
    [Required, StringLength(8192)]
    public string IdToken { get; set; } = "";
}

public sealed class GoogleLinkRequest
{
    [Required, StringLength(8192)]
    public string IdToken { get; set; } = "";
    [Required, StringLength(128)]
    public string CurrentPassword { get; set; } = "";
}

public sealed class GoogleUnlinkRequest
{
    [Required, StringLength(128)]
    public string CurrentPassword { get; set; } = "";
}

public sealed class AppleSignInRequest
{
    [Required, StringLength(8192)]
    public string IdentityToken { get; set; } = "";
    // The raw nonce the app generated; its SHA-256 (hex) went to Apple with the request.
    [StringLength(128)]
    public string? Nonce { get; set; }
    // Apple shares the name only on the first authorization, outside the token.
    [StringLength(160)]
    public string? FullName { get; set; }
}

public sealed class AppleLinkRequest
{
    [Required, StringLength(8192)]
    public string IdentityToken { get; set; } = "";
    [StringLength(128)]
    public string? Nonce { get; set; }
    [Required, StringLength(128)]
    public string CurrentPassword { get; set; } = "";
}

public sealed class AppleUnlinkRequest
{
    [Required, StringLength(128)]
    public string CurrentPassword { get; set; } = "";
}

public sealed class AuthenticatorCodeRequest
{
    [Required, StringLength(32)]
    public string Code { get; set; } = "";
}

public sealed class AuthenticatorLoginRequest
{
    [Required, StringLength(128)]
    public string ChallengeToken { get; set; } = "";
    [Required, StringLength(32)]
    public string Code { get; set; } = "";
}

public sealed record AuthenticatorChallengeResponse(bool TwoFactorRequired, string ChallengeToken, DateTimeOffset ExpiresAtUtc);
public sealed record AuthenticatorSetupResponse(string SharedKey, string AuthenticatorUri, DateTimeOffset ExpiresAtUtc);
public sealed record AuthenticatorEnabledResponse(IReadOnlyList<string> RecoveryCodes, AuthResponse Session);
public sealed record GoogleSignInConfigResponse(string? WebClientId);
public sealed record SignInMethodsResponse(bool HasPassword, bool GoogleAvailable, bool GoogleLinked, bool AuthenticatorEnabled,
    bool AppleAvailable = false, bool AppleLinked = false);
