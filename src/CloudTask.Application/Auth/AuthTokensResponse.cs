namespace CloudTask.Application.Auth;

/// <summary>Returned by login and refresh. The refresh token appears here once and is stored only as a hash.</summary>
public sealed record AuthTokensResponse(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt,
    string TokenType = "Bearer");