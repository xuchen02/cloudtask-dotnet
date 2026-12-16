using CloudTask.Application.Common;
using CloudTask.Application.Tenancy;
using CloudTask.Domain.Organizations;

namespace CloudTask.UnitTests.Application;

/// <summary>
/// Defense in depth: the HTTP role policies (#22) run first, so these checks inside the use cases
/// are never reached through the API today, which is exactly why they need their own tests.
/// </summary>
public sealed class TenantGuardTests
{
    [Fact]
    public void AUseCase_WithoutAResolvedOrganization_Refuses_InsteadOfRunningUnscoped()
    {
        var unresolved = new TenantContext();

        Assert.Throws<TenantIsolationException>(() => unresolved.EnsureResolved());
        Assert.Throws<TenantIsolationException>(() => unresolved.EnsureRoleAtLeast(Role.Viewer));
    }

    [Theory]
    [InlineData(Role.Viewer, Role.Member, false)]
    [InlineData(Role.Member, Role.Admin, false)]
    [InlineData(Role.Admin, Role.Owner, false)]
    [InlineData(Role.Member, Role.Member, true)]
    [InlineData(Role.Owner, Role.Admin, true)]
    public void EnsureRoleAtLeast_Is403_BelowTheMinimum(Role actual, Role minimum, bool allowed)
    {
        var tenant = new TenantContext();
        tenant.Set(Guid.CreateVersion7(), Guid.CreateVersion7(), actual);

        if (allowed)
        {
            tenant.EnsureRoleAtLeast(minimum);
        }
        else
        {
            var error = Assert.Throws<ForbiddenException>(() => tenant.EnsureRoleAtLeast(minimum));
            Assert.Contains(minimum.ToString(), error.Message, StringComparison.Ordinal);
        }
    }
}