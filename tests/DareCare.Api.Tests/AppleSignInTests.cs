using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using DareCare.Api.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace DareCare.Api.Tests;

public sealed class AppleSignInTests
{
    private const string BundleId = "com.darecare.patient";
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly RSA Rsa = RSA.Create(2048);
    private static readonly RsaSecurityKey AppleKey = new(Rsa) { KeyId = "apple-test-key" };

    private static AppleIdentityVerifier Verifier(string clientIds = BundleId)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:Apple:ClientIds"] = clientIds }).Build();
        var metadata = new OpenIdConnectConfiguration { Issuer = AppleIdentityVerifier.Issuer };
        metadata.SigningKeys.Add(AppleKey);
        return new AppleIdentityVerifier(config, TimeProvider.System, new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata));
    }

    private static string Token(Action<Dictionary<string, object>>? change = null, SecurityKey? key = null)
    {
        var now = DateTimeOffset.UtcNow;
        var claims = new Dictionary<string, object>
        {
            ["iss"] = AppleIdentityVerifier.Issuer, ["aud"] = BundleId, ["sub"] = "001234.apple-subject",
            ["iat"] = now.ToUnixTimeSeconds(), ["exp"] = now.AddMinutes(10).ToUnixTimeSeconds(),
            ["email"] = "abc123@privaterelay.appleid.com", ["email_verified"] = "true", ["is_private_email"] = "true",
            ["nonce"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("raw-nonce")))
        };
        change?.Invoke(claims);
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Claims = claims,
            SigningCredentials = new SigningCredentials(key ?? AppleKey, SecurityAlgorithms.RsaSha256)
        });
    }

    [Fact]
    public async Task Verifier_AcceptsAValidAppleToken()
    {
        var identity = await Verifier().VerifyAsync(Token(), "raw-nonce");
        Assert.NotNull(identity);
        Assert.Equal("001234.apple-subject", identity.Subject);
        Assert.Equal("abc123@privaterelay.appleid.com", identity.Email);
        Assert.True(identity.IsPrivateRelay);
    }

    [Fact]
    public async Task Verifier_RejectsForgedReplayedOrMismatchedTokens()
    {
        var verifier = Verifier();
        Assert.Null(await verifier.VerifyAsync(Token(key: new RsaSecurityKey(RSA.Create(2048)) { KeyId = "apple-test-key" }), "raw-nonce"));
        Assert.Null(await verifier.VerifyAsync(Token(c => c["aud"] = "com.someone.else"), "raw-nonce"));
        Assert.Null(await verifier.VerifyAsync(Token(c => c["iss"] = "https://evil.example"), "raw-nonce"));
        Assert.Null(await verifier.VerifyAsync(Token(), "other-nonce"));
        Assert.Null(await verifier.VerifyAsync(Token(), null));
        Assert.Null(await verifier.VerifyAsync(Token(c => c["email_verified"] = "false"), "raw-nonce"));
        Assert.Null(await verifier.VerifyAsync(Token(c =>
        {
            c["iat"] = DateTimeOffset.UtcNow.AddMinutes(-20).ToUnixTimeSeconds();
            c["exp"] = DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds();
        }), "raw-nonce"));
        Assert.Null(await Verifier("").VerifyAsync(Token(), "raw-nonce"));
    }

    [Fact]
    public async Task AppleAccounts_CreateOncePatientAndLinkWithRelayEmail()
    {
        await using var fx = await AccountDeletionTests.Fixture.CreateAsync();
        var accounts = new GoogleAccountService(fx.Users, fx.Db);

        var (created, linkRequired) = await accounts.FindOrCreatePatientAsync(
            GoogleAccountService.AppleProvider, "apple-sub-1", "relay1@privaterelay.appleid.com", "Mariam", Ct);
        Assert.False(linkRequired);
        Assert.NotNull(created);
        Assert.True(await accounts.IsPatientAsync(created));
        Assert.True(await accounts.IsLinkedAsync(created, GoogleAccountService.AppleProvider));
        Assert.False(await accounts.IsLinkedAsync(created));
        var (again, _) = await accounts.FindOrCreatePatientAsync(
            GoogleAccountService.AppleProvider, "apple-sub-1", "relay1@privaterelay.appleid.com", null, Ct);
        Assert.Equal(created.Id, again!.Id);

        // An existing email account is never taken over by an Apple sign-in; it must link first.
        var existing = await fx.NewPatientAsync("owner@gmail.com");
        var (none, mustLink) = await accounts.FindOrCreatePatientAsync(
            GoogleAccountService.AppleProvider, "apple-sub-2", "owner@gmail.com", null, Ct);
        Assert.Null(none);
        Assert.True(mustLink);

        // After password re-authentication, a relay address may link; another account's Apple ID may not.
        Assert.True(await accounts.LinkAsync(existing, GoogleAccountService.AppleProvider, "apple-sub-2",
            "relay2@privaterelay.appleid.com", requireSameEmail: false));
        var other = await fx.NewPatientAsync("other@gmail.com");
        Assert.False(await accounts.LinkAsync(other, GoogleAccountService.AppleProvider, "apple-sub-2",
            "relay2@privaterelay.appleid.com", requireSameEmail: false));
        Assert.True(await accounts.UnlinkAsync(existing, GoogleAccountService.AppleProvider));
        Assert.False(await accounts.IsLinkedAsync(existing, GoogleAccountService.AppleProvider));
    }
}
