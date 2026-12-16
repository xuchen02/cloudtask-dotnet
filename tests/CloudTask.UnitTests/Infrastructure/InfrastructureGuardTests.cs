using System.Security.Cryptography;

using CloudTask.Application.Tenancy;
using CloudTask.Infrastructure.Persistence;
using CloudTask.Infrastructure.Security;

using Microsoft.Extensions.Options;

namespace CloudTask.UnitTests.Infrastructure;

/// <summary>Configuration and persistence guards that protect the whole API (found by the #26 coverage report).</summary>
public sealed class InfrastructureGuardTests
{
    private static readonly string Key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    [Theory]
    [InlineData(1, 7, true)]
    [InlineData(60, 90, true)]
    [InlineData(0, 7, false)]
    [InlineData(61, 7, false)]
    [InlineData(15, 0, false)]
    [InlineData(15, 91, false)]
    public void TokenLifetimes_MustStayWithinTheirLimits(int accessMinutes, int refreshDays, bool valid)
    {
        var options = new JwtOptions { Issuer = "i", Audience = "a", SigningKey = Key, AccessTokenMinutes = accessMinutes, RefreshTokenDays = refreshDays };

        var result = new JwtOptionsValidator().Validate(Options.DefaultName, options);

        Assert.Equal(valid, result.Succeeded);
    }

    [Fact]
    public void SynchronousSaveChanges_IsBlocked_SoTenantAndActivityChecksCannotBeSkipped()
    {
        // Nothing listens on port 1: the call must fail before any connection is attempted.
        using var db = new AppDbContext(AppDbContextOptions.Create("Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x"), new TenantContext());

        Assert.Throws<NotSupportedException>(() => db.SaveChanges());
        Assert.Throws<NotSupportedException>(() => db.SaveChanges(acceptAllChangesOnSuccess: false));
    }
}