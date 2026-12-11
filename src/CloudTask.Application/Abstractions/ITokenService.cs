using CloudTask.Domain.Users;

namespace CloudTask.Application.Abstractions;

/// <summary>Creates access tokens and refresh token values. Implemented in Infrastructure (JWT).</summary>
public interface ITokenService
{
    TimeSpan RefreshTokenLifetime { get; }

    AccessToken CreateAccessToken(User user);

    /// <summary>A new random, URL-safe refresh token value (256 bits). Shown to the client once, never stored.</summary>
    string GenerateRefreshToken();

    /// <summary>
    /// Deterministic hash used to store and look up a refresh token. A fast hash (SHA-256) is enough here:
    /// unlike passwords, the token is 256 random bits, so it cannot be guessed or brute-forced.
    /// </summary>
    string HashRefreshToken(string refreshToken);
}

public sealed record AccessToken(string Token, DateTimeOffset ExpiresAt);