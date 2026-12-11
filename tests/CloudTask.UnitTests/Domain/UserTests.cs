using CloudTask.Domain.Common;
using CloudTask.Domain.Users;

namespace CloudTask.UnitTests.Domain;

public sealed class UserTests
{
    [Fact]
    public void Register_NormalizesEmailToTrimmedLowerCase()
    {
        var user = User.Register("  Ana.Garcia@Example.COM ", "hash", "Ana", TestData.Now);

        Assert.Equal("ana.garcia@example.com", user.Email);
        Assert.Equal(TestData.Now, user.CreatedAt);
        Assert.NotEqual(Guid.Empty, user.Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("no-at-sign")]
    [InlineData("@example.com")]
    [InlineData("ana@")]
    [InlineData("ana@@example.com")]
    [InlineData("ana garcia@example.com")]
    public void Register_InvalidEmail_Throws(string email)
    {
        Assert.Throws<DomainException>(() => User.Register(email, "hash", "Ana", TestData.Now));
    }

    [Fact]
    public void Register_EmailLongerThanMaximum_Throws()
    {
        var email = new string('a', User.EmailMaxLength) + "@example.com";

        Assert.Throws<DomainException>(() => User.Register(email, "hash", "Ana", TestData.Now));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Register_BlankDisplayName_Throws(string displayName)
    {
        Assert.Throws<DomainException>(() => User.Register("ana@example.com", "hash", displayName, TestData.Now));
    }

    [Fact]
    public void Register_BlankPasswordHash_Throws()
    {
        Assert.Throws<DomainException>(() => User.Register("ana@example.com", " ", "Ana", TestData.Now));
    }
}