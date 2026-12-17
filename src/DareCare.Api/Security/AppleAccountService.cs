using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace DareCare.Api.Security;

public sealed record AppleIdentity(string Subject, string Email, bool IsPrivateRelay);

public interface IAppleIdentityVerifier
{
    bool IsConfigured { get; }
    // rawNonce: the value the app generated before starting Sign in with Apple. The app sends
    // its SHA-256 (hex) to Apple, and Apple puts that hash in the token's nonce claim.
    Task<AppleIdentity?> VerifyAsync(string identityToken, string? rawNonce);
}

public sealed class AppleIdentityVerifier : IAppleIdentityVerifier
{
    public const string Issuer = "https://appleid.apple.com";
    private readonly string[] clientIds;
    private readonly TimeProvider clock;
    private readonly IConfigurationManager<OpenIdConnectConfiguration> metadata;
    private readonly JsonWebTokenHandler handler = new() { MapInboundClaims = false };

    public AppleIdentityVerifier(IConfiguration configuration, TimeProvider clock,
        IConfigurationManager<OpenIdConnectConfiguration>? metadata = null)
    {
        // Auth:Apple:ClientIds: the iOS bundle id, plus the Services ID if the web or Android uses Apple too.
        clientIds = (configuration["Auth:Apple:ClientIds"] ?? "")
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct().ToArray();
        this.clock = clock;
        this.metadata = metadata ?? new ConfigurationManager<OpenIdConnectConfiguration>(
            Issuer + "/.well-known/openid-configuration", new OpenIdConnectConfigurationRetriever(),
            new HttpDocumentRetriever { RequireHttps = true });
    }

    public bool IsConfigured => clientIds.Length > 0;

    public async Task<AppleIdentity?> VerifyAsync(string identityToken, string? rawNonce)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(identityToken)) return null;
        OpenIdConnectConfiguration config;
        try
        {
            config = await metadata.GetConfigurationAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or IOException)
        {
            return null;
        }

        var result = await handler.ValidateTokenAsync(identityToken, new TokenValidationParameters
        {
            ValidIssuer = Issuer,
            ValidAudiences = clientIds,
            IssuerSigningKeys = config.SigningKeys,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            LifetimeValidator = (notBefore, expires, _, _) =>
                expires is { } exp && exp > clock.GetUtcNow().UtcDateTime.AddSeconds(-30)
        });
        if (!result.IsValid || result.SecurityToken is not JsonWebToken token) return null;

        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        if (!token.TryGetPayloadValue<long>("iat", out var issued) || issued < now - 300 || issued > now + 30)
            return null;

        token.TryGetPayloadValue<string>("nonce", out var nonce);
        if (!string.IsNullOrEmpty(rawNonce) || !string.IsNullOrEmpty(nonce))
        {
            if (string.IsNullOrEmpty(rawNonce) || string.IsNullOrEmpty(nonce)) return null;
            var expected = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rawNonce)));
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(nonce)))
                return null;
        }

        var subject = token.Subject;
        token.TryGetPayloadValue<string>("email", out var email);
        if (subject is not { Length: > 0 and <= 255 } || email is not { Length: <= 256 } ||
            !new EmailAddressAttribute().IsValid(email) || !IsTrue(token, "email_verified"))
            return null;
        return new(subject, email.Trim().ToLowerInvariant(), IsTrue(token, "is_private_email"));
    }

    // Apple sends these claims as either JSON booleans or the strings "true" / "false".
    private static bool IsTrue(JsonWebToken token, string claim) =>
        token.TryGetPayloadValue<object>(claim, out var value) && value switch
        {
            bool b => b,
            string s => string.Equals(s, "true", StringComparison.OrdinalIgnoreCase),
            JsonElement { ValueKind: JsonValueKind.True } => true,
            JsonElement { ValueKind: JsonValueKind.String } e => string.Equals(e.GetString(), "true", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
}

public interface IAppleTokenRevoker
{
    bool IsConfigured { get; }
    Task<bool> RevokeAsync(string authorizationCode, CancellationToken ct);
}

// App Store guideline 5.1.1(v): an app that offers Sign in with Apple must revoke the user's
// Apple tokens when the account is deleted. That needs a Sign in with Apple key (.p8):
// Auth:Apple:TeamId, Auth:Apple:KeyId, Auth:Apple:PrivateKey (PEM) and Auth:Apple:RevokeClientId (bundle id).
public sealed class AppleTokenRevoker(IConfiguration configuration, HttpClient http, TimeProvider clock,
    ILogger<AppleTokenRevoker> logger) : IAppleTokenRevoker
{
    private string? TeamId => configuration["Auth:Apple:TeamId"]?.Trim();
    private string? KeyId => configuration["Auth:Apple:KeyId"]?.Trim();
    private string? PrivateKey => configuration["Auth:Apple:PrivateKey"];
    private string? ClientId => configuration["Auth:Apple:RevokeClientId"]?.Trim() is { Length: > 0 } id
        ? id
        : (configuration["Auth:Apple:ClientIds"] ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(TeamId) && !string.IsNullOrWhiteSpace(KeyId) &&
        !string.IsNullOrWhiteSpace(PrivateKey) && !string.IsNullOrWhiteSpace(ClientId);

    public async Task<bool> RevokeAsync(string authorizationCode, CancellationToken ct)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(authorizationCode)) return false;
        try
        {
            var secret = ClientSecret();
            using var tokenResponse = await http.PostAsync(AppleIdentityVerifier.Issuer + "/auth/token",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = ClientId!, ["client_secret"] = secret,
                    ["code"] = authorizationCode, ["grant_type"] = "authorization_code"
                }), ct);
            if (!tokenResponse.IsSuccessStatusCode)
            {
                logger.LogWarning("Apple token exchange failed with {Status}.", (int)tokenResponse.StatusCode);
                return false;
            }
            using var body = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync(ct));
            var (token, hint) = body.RootElement.TryGetProperty("refresh_token", out var refresh)
                ? (refresh.GetString(), "refresh_token")
                : (body.RootElement.GetProperty("access_token").GetString(), "access_token");

            using var revoke = await http.PostAsync(AppleIdentityVerifier.Issuer + "/auth/revoke",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = ClientId!, ["client_secret"] = secret,
                    ["token"] = token ?? "", ["token_type_hint"] = hint
                }), ct);
            if (!revoke.IsSuccessStatusCode)
                logger.LogWarning("Apple token revocation failed with {Status}.", (int)revoke.StatusCode);
            return revoke.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException
                                       or CryptographicException or ArgumentException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Apple token revocation failed.");
            return false;
        }
    }

    private string ClientSecret()
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(PrivateKey!.Replace("\\n", "\n"));
        var now = clock.GetUtcNow().UtcDateTime;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = TeamId,
            Audience = AppleIdentityVerifier.Issuer,
            Subject = new System.Security.Claims.ClaimsIdentity([new("sub", ClientId!)]),
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(5),
            SigningCredentials = new SigningCredentials(
                new ECDsaSecurityKey(ECDsa.Create(key.ExportParameters(true))) { KeyId = KeyId },
                SecurityAlgorithms.EcdsaSha256)
        });
    }
}
