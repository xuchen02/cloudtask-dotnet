using CloudTask.Application.Tenancy;
using CloudTask.Domain.Organizations;

namespace CloudTask.UnitTests.Application;

public sealed class TenantContextTests
{
    private static readonly Guid Org = Guid.CreateVersion7();
    private static readonly Guid User = Guid.CreateVersion7();

    [Fact]
    public void NewContext_IsUnresolved()
    {
        var tenant = new TenantContext();

        Assert.False(tenant.IsResolved);
        Assert.Equal(Guid.Empty, tenant.OrganizationId);
    }

    [Fact]
    public void Set_ResolvesTheTenant()
    {
        var tenant = new TenantContext();

        tenant.Set(Org, User, Role.Admin);

        Assert.True(tenant.IsResolved);
        Assert.Equal(Org, tenant.OrganizationId);
        Assert.Equal(User, tenant.UserId);
        Assert.Equal(Role.Admin, tenant.Role);
    }

    [Fact]
    public void Set_ToAnotherOrganizationInTheSameRequest_Throws()
    {
        var tenant = new TenantContext();
        tenant.Set(Org, User, Role.Member);

        Assert.Throws<TenantIsolationException>(() => tenant.Set(Guid.CreateVersion7(), User, Role.Member));
        Assert.Equal(Org, tenant.OrganizationId);
    }

    [Fact]
    public void Set_WithEmptyIds_Throws()
    {
        var tenant = new TenantContext();

        Assert.Throws<ArgumentException>(() => tenant.Set(Guid.Empty, User, Role.Member));
        Assert.Throws<ArgumentException>(() => tenant.Set(Org, Guid.Empty, Role.Member));
        Assert.False(tenant.IsResolved);
    }
}