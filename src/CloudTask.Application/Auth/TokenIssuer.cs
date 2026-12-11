using CloudTask.Application.Abstractions;
using CloudTask.Domain.Users;

namespace CloudTask.Application.Auth;

/// <summary>Issues an access token plus the next refresh token of a family. The caller saves the changes.</summary>
public sealed class TokenIssuer(IAppDbContext db, ITokenService tokens, TimeProvider clock)
{
    public AuthTokensResponse Issue(User user, Guid familyId)
    {
        ArgumentNullException.ThrowIfNull(user);

        var accessToken = tokens.CreateAccessToken(user);
        var refreshTokenValue = tokens.GenerateRefreshToken();
        var refreshToken = RefreshToken.Issue(
            user.Id,
            tokens.HashRefreshToken(refreshTokenValue),
            familyId,
            clock.GetUtcNow(),
            tokens.RefreshTokenLifetime);

        db.RefreshTokens.Add(refreshToken);

        return new AuthTokensResponse(accessToken.Token, accessToken.ExpiresAt, refreshTokenValue, refreshToken.ExpiresAt);
    }
}