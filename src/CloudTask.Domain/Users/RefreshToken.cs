using CloudTask.Domain.Common;

namespace CloudTask.Domain.Users;

/// <summary>
/// A long-lived credential that can be exchanged once for a new access token.
/// Only a hash of the token is stored. Tokens issued from one login share a <see cref="FamilyId"/>:
/// each refresh revokes the used token and issues the next one in the same family (rotation), and
/// presenting an already-revoked token revokes the whole family (reuse detection, RFC 9700 §4.14.2).
/// </summary>
public sealed class RefreshToken : Entity
{
    public const int TokenHashMaxLength = 128;

    private RefreshToken(Guid userId, string tokenHash, Guid familyId, DateTimeOffset createdAt, DateTimeOffset expiresAt)
    {
        UserId = userId;
        TokenHash = tokenHash;
        FamilyId = familyId;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
    }

    public Guid UserId { get; private set; }

    public string TokenHash { get; private set; }

    public Guid FamilyId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    public static RefreshToken Issue(Guid userId, string tokenHash, Guid familyId, DateTimeOffset now, TimeSpan lifetime)
    {
        if (lifetime <= TimeSpan.Zero)
        {
            throw new DomainException("Refresh token lifetime must be positive.");
        }

        return new RefreshToken(
            Guard.NotEmpty(userId, "User"),
            Guard.RequiredText(tokenHash, "Token hash", TokenHashMaxLength),
            Guard.NotEmpty(familyId, "Token family"),
            now,
            now + lifetime);
    }

    public bool IsRevoked => RevokedAt is not null;

    public bool IsExpired(DateTimeOffset now) => now >= ExpiresAt;

    public bool IsActive(DateTimeOffset now) => !IsRevoked && !IsExpired(now);

    /// <summary>Idempotent: the first revocation time is kept.</summary>
    public void Revoke(DateTimeOffset now) => RevokedAt ??= now;
}