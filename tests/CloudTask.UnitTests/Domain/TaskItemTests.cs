using CloudTask.Domain.ActivityLog;
using CloudTask.Domain.Common;
using CloudTask.Domain.Organizations;
using CloudTask.Domain.Tasks;

namespace CloudTask.UnitTests.Domain;

public sealed class TaskItemTests
{
    private static readonly Guid Actor = TestData.NewId();

    /// <summary>
    /// The specification of allowed transitions, written independently of the production table
    /// so that a mistake in <see cref="TaskStatusTransitions"/> cannot hide itself.
    /// </summary>
    private static readonly HashSet<(TaskItemStatus From, TaskItemStatus To)> AllowedTransitions =
    [
        (TaskItemStatus.Todo, TaskItemStatus.InProgress),
        (TaskItemStatus.Todo, TaskItemStatus.Cancelled),
        (TaskItemStatus.InProgress, TaskItemStatus.Todo),
        (TaskItemStatus.InProgress, TaskItemStatus.InReview),
        (TaskItemStatus.InProgress, TaskItemStatus.Cancelled),
        (TaskItemStatus.InReview, TaskItemStatus.InProgress),
        (TaskItemStatus.InReview, TaskItemStatus.Done),
        (TaskItemStatus.InReview, TaskItemStatus.Cancelled),
        (TaskItemStatus.Done, TaskItemStatus.InProgress),
    ];

    public static TheoryData<TaskItemStatus, TaskItemStatus, bool> AllStatusPairs()
    {
        var data = new TheoryData<TaskItemStatus, TaskItemStatus, bool>();
        foreach (var from in Enum.GetValues<TaskItemStatus>())
        {
            foreach (var to in Enum.GetValues<TaskItemStatus>().Where(to => to != from))
            {
                data.Add(from, to, AllowedTransitions.Contains((from, to)));
            }
        }

        return data;
    }

    [Fact]
    public void Create_TakesOrganizationFromProjectAndStartsInTodo()
    {
        var project = TestData.NewProject();

        var task = TaskItem.Create(project, "  Write API docs ", null, TaskPriority.High, new DateOnly(2027, 1, 15), Actor, TestData.Now);

        Assert.Equal(project.OrganizationId, task.OrganizationId);
        Assert.Equal(project.Id, task.ProjectId);
        Assert.Equal("Write API docs", task.Title);
        Assert.Equal(TaskItemStatus.Todo, task.Status);
        Assert.Null(task.AssigneeId);
        Assert.Equal(ActivityAction.Created, Assert.Single(task.PendingActivity).Action);
    }

    [Fact]
    public void Create_InArchivedProject_Throws()
    {
        var project = TestData.NewProject();
        project.Archive(Actor, TestData.Now);

        Assert.Throws<DomainException>(() => TaskItem.Create(project, "Title", null, TaskPriority.Low, null, Actor, TestData.Now));
    }

    [Fact]
    public void Create_TitleLongerThanMaximum_Throws()
    {
        var title = new string('x', TaskItem.TitleMaxLength + 1);

        Assert.Throws<DomainException>(() => TaskItem.Create(TestData.NewProject(), title, null, TaskPriority.Low, null, Actor, TestData.Now));
    }

    [Fact]
    public void Create_UndefinedPriority_Throws()
    {
        Assert.Throws<DomainException>(() => TaskItem.Create(TestData.NewProject(), "Title", null, (TaskPriority)99, null, Actor, TestData.Now));
    }

    [Theory]
    [MemberData(nameof(AllStatusPairs))]
    public void ChangeStatus_FollowsLifecycle(TaskItemStatus from, TaskItemStatus to, bool allowed)
    {
        var task = NewTaskIn(from);

        if (allowed)
        {
            task.ChangeStatus(to, Actor, TestData.Later);
            Assert.Equal(to, task.Status);
        }
        else
        {
            Assert.Throws<DomainException>(() => task.ChangeStatus(to, Actor, TestData.Later));
            Assert.Equal(from, task.Status);
        }
    }

    [Fact]
    public void ChangeStatus_RecordsOldAndNewStatusAndUpdatesTimestamp()
    {
        var task = NewTask();

        task.ChangeStatus(TaskItemStatus.InProgress, Actor, TestData.Later);

        var entry = Assert.Single(task.PendingActivity);
        Assert.Equal(ActivityAction.StatusChanged, entry.Action);
        Assert.Equal(new FieldChange("Status", "Todo", "InProgress"), Assert.Single(entry.Changes));
        Assert.Equal(TestData.Later, task.UpdatedAt);
    }

    [Fact]
    public void ChangeStatus_ToCurrentStatus_IsNoOp()
    {
        var task = NewTask();

        task.ChangeStatus(TaskItemStatus.Todo, Actor, TestData.Later);

        Assert.Empty(task.PendingActivity);
        Assert.Equal(TestData.Now, task.UpdatedAt);
    }

    [Fact]
    public void AssignTo_MemberOfSameOrganization_RecordsActivity()
    {
        var task = NewTask();
        var member = TestData.NewMembership(task.OrganizationId);

        task.AssignTo(member, Actor, TestData.Later);

        Assert.Equal(member.UserId, task.AssigneeId);
        Assert.Equal(ActivityAction.Assigned, Assert.Single(task.PendingActivity).Action);
    }

    [Fact]
    public void AssignTo_MemberOfAnotherOrganization_Throws()
    {
        var task = NewTask();
        var outsider = TestData.NewMembership(TestData.NewId());

        Assert.Throws<DomainException>(() => task.AssignTo(outsider, Actor, TestData.Later));
        Assert.Null(task.AssigneeId);
    }

    [Fact]
    public void AssignTo_SameAssigneeTwice_RecordsOnce()
    {
        var task = NewTask();
        var member = TestData.NewMembership(task.OrganizationId, Role.Viewer);

        task.AssignTo(member, Actor, TestData.Later);
        task.AssignTo(member, Actor, TestData.Later);

        Assert.Single(task.PendingActivity);
    }

    [Fact]
    public void Unassign_RemovesAssigneeAndRecordsActivity()
    {
        var task = NewTask();
        task.AssignTo(TestData.NewMembership(task.OrganizationId), Actor, TestData.Now);
        task.ClearPendingActivity();

        task.Unassign(Actor, TestData.Later);

        Assert.Null(task.AssigneeId);
        Assert.Equal(ActivityAction.Unassigned, Assert.Single(task.PendingActivity).Action);
    }

    [Fact]
    public void UpdateDetails_RecordsOnlyChangedFields()
    {
        var task = NewTask();

        task.UpdateDetails("Write API docs", null, TaskPriority.Critical, new DateOnly(2027, 2, 1), Actor, TestData.Later);

        var changes = Assert.Single(task.PendingActivity).Changes;
        Assert.Equal(
            [new FieldChange("Priority", "Medium", "Critical"), new FieldChange("DueDate", null, "2027-02-01")],
            changes);
    }

    [Fact]
    public void CancelledTask_CannotBeModified()
    {
        var task = NewTaskIn(TaskItemStatus.Cancelled);

        Assert.Throws<DomainException>(() => task.UpdateDetails("New title", null, TaskPriority.Low, null, Actor, TestData.Later));
        Assert.Throws<DomainException>(() => task.AssignTo(TestData.NewMembership(task.OrganizationId), Actor, TestData.Later));
        Assert.Throws<DomainException>(() => task.Unassign(Actor, TestData.Later));
    }

    private static TaskItem NewTask()
    {
        var task = TaskItem.Create(TestData.NewProject(), "Write API docs", null, TaskPriority.Medium, null, Actor, TestData.Now);
        task.ClearPendingActivity();
        return task;
    }

    /// <summary>Builds a task in the given status by walking the lifecycle, so tests use only public behavior.</summary>
    private static TaskItem NewTaskIn(TaskItemStatus status)
    {
        var task = NewTask();
        TaskItemStatus[] path = status switch
        {
            TaskItemStatus.Todo => [],
            TaskItemStatus.InProgress => [TaskItemStatus.InProgress],
            TaskItemStatus.InReview => [TaskItemStatus.InProgress, TaskItemStatus.InReview],
            TaskItemStatus.Done => [TaskItemStatus.InProgress, TaskItemStatus.InReview, TaskItemStatus.Done],
            TaskItemStatus.Cancelled => [TaskItemStatus.Cancelled],
            _ => throw new ArgumentOutOfRangeException(nameof(status)),
        };

        foreach (var step in path)
        {
            task.ChangeStatus(step, Actor, TestData.Now);
        }

        task.ClearPendingActivity();
        return task;
    }
}