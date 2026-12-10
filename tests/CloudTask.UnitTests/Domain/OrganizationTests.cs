using CloudTask.Domain.Common;
using CloudTask.Domain.Organizations;

namespace CloudTask.UnitTests.Domain;

public sealed class OrganizationTests
{
    [Fact]
    public void Create_MakesCreatorTheOwner()
    {
        var creatorId = TestData.NewId();

        var (organization, owner) = Organization.Create(" Acme Corp ", "acme-corp", creatorId, TestData.Now);

        Assert.Equal("Acme Corp", organization.Name);
        Assert.Equal(organization.Id, owner.OrganizationId);
        Assert.Equal(creatorId, owner.UserId);
        Assert.Equal(Role.Owner, owner.Role);
    }

    [Theory]
    [InlineData("acme")]
    [InlineData("acme-corp")]
    [InlineData("team-42")]
    [InlineData("a1b")]
    public void Create_ValidSlug_IsAccepted(string slug)
    {
        var (organization, _) = Organization.Create("Acme", slug, TestData.NewId(), TestData.Now);

        Assert.Equal(slug, organization.Slug);
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("Acme")]
    [InlineData("acme_corp")]
    [InlineData("-acme")]
    [InlineData("acme-")]
    [InlineData("acme--corp")]
    [InlineData("acme corp")]
    [InlineData("")]
    public void Create_InvalidSlug_Throws(string slug)
    {
        Assert.Throws<DomainException>(() => Organization.Create("Acme", slug, TestData.NewId(), TestData.Now));
    }

    [Fact]
    public void Create_WithoutCreator_Throws()
    {
        Assert.Throws<DomainException>(() => Organization.Create("Acme", "acme", Guid.Empty, TestData.Now));
    }
}