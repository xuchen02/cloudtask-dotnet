using CloudTask.Domain.ActivityLog;
using CloudTask.Domain.Common;
using CloudTask.Domain.Projects;

namespace CloudTask.UnitTests.Domain;

public sealed class ProjectTests
{
    [Fact]
    public void Create_RecordsCreatedActivity()
    {
        var organizationId = TestData.NewId();
        var actorId = TestData.NewId();

        var project = Project.Create(organizationId, " Website ", "  ", actorId, TestData.Now);

        Assert.Equal("Website", project.Name);
        Assert.Null(project.Description);
        Assert.False(project.IsArchived);
        var entry = Assert.Single(project.PendingActivity);
        Assert.Equal(ActivityAction.Created, entry.Action);
        Assert.Equal(ActivityEntityType.Project, entry.EntityType);
        Assert.Equal(project.Id, entry.EntityId);
        Assert.Equal(organizationId, entry.OrganizationId);
        Assert.Equal(actorId, entry.ActorId);
    }

    [Fact]
    public void Create_WithoutOrganization_Throws()
    {
        Assert.Throws<DomainException>(() => Project.Create(Guid.Empty, "Website", null, TestData.NewId(), TestData.Now));
    }

    [Fact]
    public void UpdateDetails_RecordsOnlyChangedFields()
    {
        var project = TestData.NewProject();
        project.ClearPendingActivity();

        project.UpdateDetails("Website relaunch", "New landing page", TestData.NewId(), TestData.Later);

        var entry = Assert.Single(project.PendingActivity);
        var change = Assert.Single(entry.Changes);
        Assert.Equal(new FieldChange("Description", null, "New landing page"), change);
    }

    [Fact]
    public void UpdateDetails_WithoutChanges_RecordsNothing()
    {
        var project = TestData.NewProject();
        project.ClearPendingActivity();

        project.UpdateDetails("Website relaunch", null, TestData.NewId(), TestData.Later);

        Assert.Empty(project.PendingActivity);
    }

    [Fact]
    public void Archive_IsIdempotent()
    {
        var project = TestData.NewProject();
        project.ClearPendingActivity();

        project.Archive(TestData.NewId(), TestData.Later);
        project.Archive(TestData.NewId(), TestData.Later);

        Assert.True(project.IsArchived);
        Assert.Equal(ActivityAction.Archived, Assert.Single(project.PendingActivity).Action);
    }

    [Fact]
    public void UpdateDetails_WhenArchived_Throws()
    {
        var project = TestData.NewProject();
        project.Archive(TestData.NewId(), TestData.Now);

        Assert.Throws<DomainException>(() => project.UpdateDetails("Other", null, TestData.NewId(), TestData.Later));
    }
}