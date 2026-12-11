using CloudTask.Domain.Common;
using CloudTask.Domain.Users;

namespace CloudTask.UnitTests.Domain;

public sealed class RefreshTokenTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Week = TimeSpan.FromDays(7);

    private static RefreshToken NewToken() => RefreshToken.Issue(Guid.CreateVersion7(), "hash", Guid.CreateVersion7(), Now, Week);

    [Fact]
    public void Issue_SetsExpiryFromLifetime_AndIsActive()
    {
        var token = NewToken();

        Assert.Equal(Now + Week, token.ExpiresAt);
        Assert.True(token.IsActive(Now));
        Assert.False(token.IsRevoked);
    }

    [Fact]
    public void Token_ExpiresExactlyAtExpiresAt()
    {
        var token = NewToken();

        Assert.True(token.IsActive(Now + Week - TimeSpan.FromSeconds(1)));
        Assert.True(token.IsExpired(Now + Week));
        Assert.False(token.IsActive(Now + Week));
    }

    [Fact]
    public void Revoke_IsIdempotent_AndKeepsTheFirstTime()
    {
        var token = NewToken();

        token.Revoke(Now.AddMinutes(1));
        token.Revoke(Now.AddMinutes(5));

        Assert.Equal(Now.AddMinutes(1), token.RevokedAt);
        Assert.False(token.IsActive(Now.AddMinutes(2)));
    }

    [Fact]
    public void Issue_RejectsInvalidInput()
    {
        Assert.Throws<DomainException>(() => RefreshToken.Issue(Guid.Empty, "hash", Guid.CreateVersion7(), Now, Week));
        Assert.Throws<DomainException>(() => RefreshToken.Issue(Guid.CreateVersion7(), " ", Guid.CreateVersion7(), Now, Week));
        Assert.Throws<DomainException>(() => RefreshToken.Issue(Guid.CreateVersion7(), "hash", Guid.Empty, Now, Week));
        Assert.Throws<DomainException>(() => RefreshToken.Issue(Guid.CreateVersion7(), "hash", Guid.CreateVersion7(), Now, TimeSpan.Zero));
    }
}