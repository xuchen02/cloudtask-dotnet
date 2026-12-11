using System.Security.Cryptography;

using CloudTask.Application.Abstractions;
using CloudTask.Domain.Users;
using CloudTask.Infrastructure;
using CloudTask.Infrastructure.Security;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CloudTask.UnitTests.Infrastructure;

public sealed class JwtTokenServiceTests
{
    private static readonly string Key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private static readonly User Ana = User.Register("ana@example.com", "hash", "Ana", DateTimeOffset.UtcNow);

    private static readonly ITokenService Tokens = new ServiceCollection()
        .AddInfrastructure("Host=unused")
        .Configure<JwtOptions>(o =>
        {
            o.Issuer = "test-issuer";
            o.Audience = "test-audience";
            o.SigningKey = Key;
        })
        .BuildServiceProvider()
        .GetRequiredService<ITokenService>();

    [Fact]
    public async Task AccessToken_IsSignedHs256_WithIdentityClaimsOnly_AndExpiresIn15Minutes()
    {
        var accessToken = Tokens.CreateAccessToken(Ana);

        var result = await new JsonWebTokenHandler().ValidateTokenAsync(accessToken.Token, new TokenValidationParameters
        {
            ValidIssuer = "test-issuer",
            ValidAudience = "test-audience",
            IssuerSigningKey = new SymmetricSecurityKey(Convert.FromBase64String(Key)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        });

        Assert.True(result.IsValid, result.Exception?.Message);
        var jwt = (JsonWebToken)result.SecurityToken;
        Assert.Equal(SecurityAlgorithms.HmacSha256, jwt.Alg);
        Assert.Equal(Ana.Id.ToString(), jwt.Subject);
        Assert.Equal(Ana.Email, jwt.GetClaim(JwtRegisteredClaimNames.Email).Value);
        Assert.False(string.IsNullOrEmpty(jwt.Id));
        Assert.Equal(TimeSpan.FromMinutes(15), jwt.ValidTo - jwt.IssuedAt);
        Assert.Equal(new DateTimeOffset(jwt.ValidTo, TimeSpan.Zero), accessToken.ExpiresAt);
        Assert.DoesNotContain(jwt.Claims, c => c.Type is "role" or "org");
    }

    [Fact]
    public async Task AccessToken_SignedWithAnotherKey_IsRejected()
    {
        var token = Tokens.CreateAccessToken(Ana).Token;

        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = "test-issuer",
            ValidAudience = "test-audience",
            IssuerSigningKey = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)),
        });

        Assert.False(result.IsValid);
    }

    [Fact]
    public void RefreshTokens_Are256BitRandomAndUrlSafe()
    {
        var values = Enumerable.Range(0, 100).Select(_ => Tokens.GenerateRefreshToken()).ToList();

        Assert.Equal(100, values.Distinct().Count());
        Assert.All(values, v =>
        {
            Assert.Equal(43, v.Length); // 32 bytes in base64url without padding
            Assert.Matches("^[A-Za-z0-9_-]+$", v);
        });
    }

    [Fact]
    public void RefreshTokenHash_IsDeterministicSha256Hex_AndNotTheToken()
    {
        var token = Tokens.GenerateRefreshToken();

        var hash = Tokens.HashRefreshToken(token);

        Assert.Equal(hash, Tokens.HashRefreshToken(token));
        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.NotEqual(Tokens.HashRefreshToken(Tokens.GenerateRefreshToken()), hash);
    }

    [Theory]
    [InlineData("", "aud", "key", "Jwt:Issuer")]
    [InlineData("iss", "", "key", "Jwt:Audience")]
    [InlineData("iss", "aud", "", "Jwt:SigningKey")]
    [InlineData("iss", "aud", "short", "Jwt:SigningKey")]
    [InlineData("iss", "aud", "not base64!", "Jwt:SigningKey")]
    public void OptionsValidator_RejectsMissingOrWeakSettings(string issuer, string audience, string key, string expectedField)
    {
        var options = new JwtOptions
        {
            Issuer = issuer,
            Audience = audience,
            SigningKey = key switch
            {
                "key" => Key,
                "short" => Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)),
                _ => key,
            },
        };

        var result = new JwtOptionsValidator().Validate(Options.DefaultName, options);

        Assert.True(result.Failed);
        Assert.Contains(expectedField, result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void OptionsValidator_AcceptsValidSettings() =>
        Assert.True(new JwtOptionsValidator().Validate(Options.DefaultName, new JwtOptions { Issuer = "i", Audience = "a", SigningKey = Key }).Succeeded);
}