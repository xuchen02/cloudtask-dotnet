using CloudTask.Domain.Common;
using CloudTask.Domain.Organizations;

namespace CloudTask.UnitTests.Domain;

public sealed class RolePolicyTests
{
    [Theory]
    // Owner manages everyone except the Owner role itself.
    [InlineData(Role.Owner, Role.Member, Role.Admin, true)]
    [InlineData(Role.Owner, Role.Admin, Role.Viewer, true)]
    [InlineData(Role.Owner, Role.Viewer, Role.Member, true)]
    [InlineData(Role.Owner, Role.Member, Role.Owner, false)]
    [InlineData(Role.Owner, Role.Owner, Role.Admin, false)]
    // Admin manages Members and Viewers only, and cannot create Admins.
    [InlineData(Role.Admin, Role.Member, Role.Viewer, true)]
    [InlineData(Role.Admin, Role.Viewer, Role.Member, true)]
    [InlineData(Role.Admin, Role.Member, Role.Admin, false)]
    [InlineData(Role.Admin, Role.Admin, Role.Member, false)]
    [InlineData(Role.Admin, Role.Owner, Role.Member, false)]
    // Members and Viewers manage nobody.
    [InlineData(Role.Member, Role.Viewer, Role.Member, false)]
    [InlineData(Role.Viewer, Role.Member, Role.Viewer, false)]
    public void CanChangeRole_FollowsRoleHierarchy(Role actor, Role current, Role target, bool expected)
    {
        Assert.Equal(expected, RolePolicy.CanChangeRole(actor, current, target));
    }

    [Theory]
    [InlineData(Role.Owner, Role.Admin, true)]
    [InlineData(Role.Owner, Role.Owner, false)]
    [InlineData(Role.Admin, Role.Member, true)]
    [InlineData(Role.Admin, Role.Admin, false)]
    [InlineData(Role.Member, Role.Viewer, false)]
    public void CanRemoveMember_FollowsRoleHierarchy(Role actor, Role target, bool expected)
    {
        Assert.Equal(expected, RolePolicy.CanRemoveMember(actor, target));
    }

    [Theory]
    [InlineData(Role.Owner, Role.Admin, true)]
    [InlineData(Role.Owner, Role.Owner, false)]
    [InlineData(Role.Admin, Role.Member, true)]
    [InlineData(Role.Admin, Role.Admin, false)]
    [InlineData(Role.Member, Role.Member, false)]
    public void CanAddMember_FollowsRoleHierarchy(Role actor, Role newMemberRole, bool expected)
    {
        Assert.Equal(expected, RolePolicy.CanAddMember(actor, newMemberRole));
    }

    [Fact]
    public void MembershipCreate_WithOwnerRole_Throws()
    {
        Assert.Throws<DomainException>(() => Membership.Create(TestData.NewId(), TestData.NewId(), Role.Owner, TestData.Now));
    }

    [Fact]
    public void MembershipChangeRole_WhenAllowed_UpdatesRole()
    {
        var membership = TestData.NewMembership(TestData.NewId(), Role.Member);

        membership.ChangeRole(Role.Viewer, actorRole: Role.Admin);

        Assert.Equal(Role.Viewer, membership.Role);
    }

    [Fact]
    public void MembershipChangeRole_WhenNotAllowed_ThrowsAndKeepsRole()
    {
        var membership = TestData.NewMembership(TestData.NewId(), Role.Member);

        Assert.Throws<DomainException>(() => membership.ChangeRole(Role.Admin, actorRole: Role.Admin));
        Assert.Equal(Role.Member, membership.Role);
    }

    [Fact]
    public void MembershipHasAtLeast_ComparesByPrivilege()
    {
        var admin = TestData.NewMembership(TestData.NewId(), Role.Admin);

        Assert.True(admin.HasAtLeast(Role.Member));
        Assert.True(admin.HasAtLeast(Role.Admin));
        Assert.False(admin.HasAtLeast(Role.Owner));
    }
}