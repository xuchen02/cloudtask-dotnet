using CloudTask.Domain.ActivityLog;
using CloudTask.Domain.Common;
using CloudTask.Domain.Organizations;
using CloudTask.Domain.Projects;

namespace CloudTask.UnitTests.Domain;

public sealed class MembershipAndProjectEdgeCaseTests
{
    private static readonly Guid Actor = TestData.NewId();

    [Fact]
    public void Membership_NeedsAnOrganization_AUser_AndADefinedRole()
    {
        Assert.Throws<DomainException>(() => Membership.Create(Guid.Empty, TestData.NewId(), Role.Member, TestData.Now));
        Assert.Throws<DomainException>(() => Membership.Create(TestData.NewId(), Guid.Empty, Role.Member, TestData.Now));
        Assert.Throws<DomainException>(() => Membership.Create(TestData.NewId(), TestData.NewId(), (Role)99, TestData.Now));
    }

    [Fact]
    public void ChangeRole_ToAnUndefinedRole_IsRejected_EvenForTheOwner()
    {
        var membership = TestData.NewMembership(TestData.NewId(), Role.Viewer);

        Assert.Throws<DomainException>(() => membership.ChangeRole((Role)99, Role.Owner));
        Assert.Equal(Role.Viewer, membership.Role);
    }

    [Fact]
    public void TheCreatorsMembership_IsTheOnlyWayToBecomeOwner()
    {
        var creator = TestData.NewId();

        var (organization, owner) = Organization.Create("Acme", "acme", creator, TestData.Now);

        Assert.Equal((organization.Id, creator, Role.Owner, TestData.Now), (owner.OrganizationId, owner.UserId, owner.Role, owner.JoinedAt));
        Assert.Throws<DomainException>(() => TestData.NewMembership(organization.Id).ChangeRole(Role.Owner, Role.Owner));
    }

    [Fact]
    public void Archive_RecordsWhoArchivedIt_Once()
    {
        var project = NewProject();

        project.Archive(Actor, TestData.Later);
        project.Archive(Actor, TestData.Later.AddHours(1));

        var entry = Assert.Single(project.PendingActivity);
        Assert.Equal((ActivityAction.Archived, Actor, TestData.Later, ActivityEntityType.Project), (entry.Action, entry.ActorId, entry.OccurredAt, entry.EntityType));
        Assert.Empty(entry.Changes);
    }

    [Fact]
    public void UpdateDetails_CanClearTheDescription_AndRecordsTheOldValue()
    {
        var project = Project.Create(TestData.NewId(), "Website", "Public site", Actor, TestData.Now);
        project.ClearPendingActivity();

        project.UpdateDetails("Website", "  ", Actor, TestData.Later);

        Assert.Null(project.Description);
        Assert.Equal(new FieldChange("Description", "Public site", null), Assert.Single(Assert.Single(project.PendingActivity).Changes));
    }

    [Fact]
    public void Create_RecordsTheCreator_AndNeedsOne()
    {
        var project = Project.Create(TestData.NewId(), "Website", null, Actor, TestData.Now);

        Assert.Equal(Actor, project.CreatedBy);
        Assert.Equal(Actor, Assert.Single(project.PendingActivity).ActorId);
        Assert.Throws<DomainException>(() => Project.Create(TestData.NewId(), "Website", null, Guid.Empty, TestData.Now));
    }

    private static Project NewProject()
    {
        var project = Project.Create(TestData.NewId(), "Website", null, Actor, TestData.Now);
        project.ClearPendingActivity();
        return project;
    }
}