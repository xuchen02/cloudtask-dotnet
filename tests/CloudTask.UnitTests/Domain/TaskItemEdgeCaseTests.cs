using CloudTask.Domain.ActivityLog;
using CloudTask.Domain.Common;
using CloudTask.Domain.Tasks;

namespace CloudTask.UnitTests.Domain;

/// <summary>Task rules beyond the happy paths in <see cref="TaskItemTests"/>: no-ops, clearing, history.</summary>
public sealed class TaskItemEdgeCaseTests
{
    private static readonly Guid Actor = TestData.NewId();

    [Fact]
    public void UpdateDetails_WithTheSameValues_ChangesNothing_AndRecordsNothing()
    {
        var task = NewTask(description: "Notes", dueDate: new DateOnly(2027, 1, 31));

        task.UpdateDetails(" Write docs ", "Notes", TaskPriority.High, new DateOnly(2027, 1, 31), Actor, TestData.Later);

        Assert.Empty(task.PendingActivity);
        Assert.Equal(TestData.Now, task.UpdatedAt);
    }

    [Fact]
    public void UpdateDetails_CanClearTheDescriptionAndDueDate_AndRecordsTheOldValues()
    {
        var task = NewTask(description: "Notes", dueDate: new DateOnly(2027, 1, 31));

        task.UpdateDetails("Write docs", null, TaskPriority.High, null, Actor, TestData.Later);

        Assert.Null(task.Description);
        Assert.Null(task.DueDate);
        var entry = Assert.Single(task.PendingActivity);
        Assert.Equal(ActivityAction.Updated, entry.Action);
        Assert.Equal(
            [new FieldChange("Description", "Notes", null), new FieldChange("DueDate", "2027-01-31", null)],
            entry.Changes);
        Assert.Equal(TestData.Later, task.UpdatedAt);
    }

    [Fact]
    public void UpdateDetails_WithAnUndefinedPriority_ChangesNothing()
    {
        var task = NewTask();

        Assert.Throws<DomainException>(() => task.UpdateDetails("New title", null, (TaskPriority)99, null, Actor, TestData.Later));

        Assert.Equal(("Write docs", TaskPriority.High), (task.Title, task.Priority));
        Assert.Empty(task.PendingActivity);
    }

    [Fact]
    public void Unassign_WhenNobodyIsAssigned_IsANoOp()
    {
        var task = NewTask();

        task.Unassign(Actor, TestData.Later);

        Assert.Null(task.AssigneeId);
        Assert.Empty(task.PendingActivity);
        Assert.Equal(TestData.Now, task.UpdatedAt);
    }

    [Fact]
    public void Reassigning_RecordsThePreviousAndTheNewAssignee()
    {
        var task = NewTask();
        var first = TestData.NewMembership(task.OrganizationId);
        var second = TestData.NewMembership(task.OrganizationId);
        task.AssignTo(first, Actor, TestData.Now);
        task.ClearPendingActivity();

        task.AssignTo(second, Actor, TestData.Later);

        var entry = Assert.Single(task.PendingActivity);
        Assert.Equal(new FieldChange("AssigneeId", first.UserId.ToString(), second.UserId.ToString()), Assert.Single(entry.Changes));
    }

    [Fact]
    public void RecordDeletion_KeepsWhoDeletedWhatInTheHistory()
    {
        var task = NewTask();

        task.RecordDeletion(Actor, TestData.Later);

        var entry = Assert.Single(task.PendingActivity);
        Assert.Equal((ActivityAction.Deleted, Actor, task.Id, ActivityEntityType.Task), (entry.Action, entry.ActorId, entry.EntityId, entry.EntityType));
        Assert.Equal(new FieldChange("Title", "Write docs", null), Assert.Single(entry.Changes));
    }

    [Fact]
    public void EveryChange_NeedsAnActor()
    {
        var task = NewTask();

        Assert.Throws<DomainException>(() => TaskItem.Create(TestData.NewProject(), "Title", null, TaskPriority.Low, null, Guid.Empty, TestData.Now));
        Assert.Throws<DomainException>(() => task.ChangeStatus(TaskItemStatus.InProgress, Guid.Empty, TestData.Later));
        Assert.Throws<DomainException>(() => task.RecordDeletion(Guid.Empty, TestData.Later));
    }

    [Fact]
    public void AnInvalidTransition_SaysWhichMovesAreAllowed()
    {
        var task = NewTask();

        var error = Assert.Throws<DomainException>(() => task.ChangeStatus(TaskItemStatus.Done, Actor, TestData.Later));

        Assert.Equal("A task cannot move from Todo to Done. Allowed: InProgress, Cancelled.", error.Message);
    }

    [Fact]
    public void Cancelled_IsFinal()
    {
        Assert.Empty(TaskStatusTransitions.AllowedFrom(TaskItemStatus.Cancelled));
        Assert.Empty(TaskStatusTransitions.AllowedFrom((TaskItemStatus)99));
        Assert.False(TaskStatusTransitions.CanTransition((TaskItemStatus)99, TaskItemStatus.Todo));
    }

    [Fact]
    public void ClearPendingActivity_EmptiesTheQueue_ButKeepsTheTask()
    {
        var task = TaskItem.Create(TestData.NewProject(), "Write docs", null, TaskPriority.High, null, Actor, TestData.Now);
        Assert.Single(task.PendingActivity);

        task.ClearPendingActivity();

        Assert.Empty(task.PendingActivity);
        Assert.Equal("Write docs", task.Title);
    }

    private static TaskItem NewTask(string? description = null, DateOnly? dueDate = null)
    {
        var task = TaskItem.Create(TestData.NewProject(), "Write docs", description, TaskPriority.High, dueDate, Actor, TestData.Now);
        task.ClearPendingActivity();
        return task;
    }
}