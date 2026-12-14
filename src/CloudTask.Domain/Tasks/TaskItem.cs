using System.Globalization;

using CloudTask.Domain.ActivityLog;
using CloudTask.Domain.Common;
using CloudTask.Domain.Organizations;
using CloudTask.Domain.Projects;

namespace CloudTask.Domain.Tasks;

/// <summary>
/// A unit of work inside a project. Named <c>TaskItem</c> because <c>Task</c> would collide
/// with <see cref="System.Threading.Tasks.Task"/> everywhere in async code.
/// </summary>
public sealed class TaskItem : TrackedTenantEntity
{
    public const int TitleMaxLength = 200;
    public const int DescriptionMaxLength = 4000;

    private TaskItem(
        Guid organizationId,
        Guid projectId,
        string title,
        string? description,
        TaskPriority priority,
        DateOnly? dueDate,
        DateTimeOffset createdAt)
        : base(organizationId)
    {
        ProjectId = projectId;
        Title = title;
        Description = description;
        Priority = priority;
        DueDate = dueDate;
        Status = TaskItemStatus.Todo;
        CreatedAt = createdAt;
        UpdatedAt = createdAt;
    }

    public Guid ProjectId { get; private set; }

    public string Title { get; private set; }

    public string? Description { get; private set; }

    public TaskItemStatus Status { get; private set; }

    public TaskPriority Priority { get; private set; }

    public Guid? AssigneeId { get; private set; }

    public DateOnly? DueDate { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    protected override ActivityEntityType ActivityEntityType => ActivityEntityType.Task;

    /// <summary>
    /// Creates a task in <paramref name="project"/>. The organization is taken from the project,
    /// so a task can never belong to a different tenant than its project.
    /// </summary>
    public static TaskItem Create(
        Project project,
        string title,
        string? description,
        TaskPriority priority,
        DateOnly? dueDate,
        Guid actorId,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(project);
        project.EnsureNotArchived();
        EnsureDefined(priority);

        var task = new TaskItem(
            project.OrganizationId,
            project.Id,
            Guard.RequiredText(title, "Title", TitleMaxLength),
            Guard.OptionalText(description, "Description", DescriptionMaxLength),
            priority,
            dueDate,
            now);

        task.RecordActivity(Guard.NotEmpty(actorId, "Actor"), ActivityAction.Created, now, new FieldChange(nameof(Title), null, task.Title));
        return task;
    }

    public void UpdateDetails(string title, string? description, TaskPriority priority, DateOnly? dueDate, Guid actorId, DateTimeOffset now)
    {
        EnsureModifiable();
        EnsureDefined(priority);

        var newTitle = Guard.RequiredText(title, "Title", TitleMaxLength);
        var newDescription = Guard.OptionalText(description, "Description", DescriptionMaxLength);

        var changes = new List<FieldChange>();
        AddIfChanged(changes, nameof(Title), Title, newTitle);
        AddIfChanged(changes, nameof(Description), Description, newDescription);
        AddIfChanged(changes, nameof(Priority), Priority.ToString(), priority.ToString());
        AddIfChanged(changes, nameof(DueDate), Format(DueDate), Format(dueDate));

        if (changes.Count == 0)
        {
            return;
        }

        Title = newTitle;
        Description = newDescription;
        Priority = priority;
        DueDate = dueDate;
        Touch(actorId, ActivityAction.Updated, now, [.. changes]);
    }

    /// <summary>Moves the task through its lifecycle. Setting the current status again is a no-op.</summary>
    public void ChangeStatus(TaskItemStatus newStatus, Guid actorId, DateTimeOffset now)
    {
        if (newStatus == Status)
        {
            return;
        }

        if (!TaskStatusTransitions.CanTransition(Status, newStatus))
        {
            throw new DomainException(
                $"A task cannot move from {Status} to {newStatus}. Allowed: {string.Join(", ", TaskStatusTransitions.AllowedFrom(Status))}.");
        }

        var oldStatus = Status;
        Status = newStatus;
        Touch(actorId, ActivityAction.StatusChanged, now, new FieldChange(nameof(Status), oldStatus.ToString(), newStatus.ToString()));
    }

    /// <summary>
    /// Assigns the task to a member. Taking the <see cref="Membership"/> (not a user id) makes
    /// "the assignee belongs to the same organization" a rule the compiler helps enforce.
    /// </summary>
    public void AssignTo(Membership assignee, Guid actorId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(assignee);
        EnsureModifiable();

        if (assignee.OrganizationId != OrganizationId)
        {
            throw new DomainException("A task can only be assigned to a member of its organization.");
        }

        if (AssigneeId == assignee.UserId)
        {
            return;
        }

        var previous = AssigneeId;
        AssigneeId = assignee.UserId;
        Touch(actorId, ActivityAction.Assigned, now, new FieldChange(nameof(AssigneeId), Format(previous), Format(AssigneeId)));
    }

    public void Unassign(Guid actorId, DateTimeOffset now)
    {
        EnsureModifiable();

        if (AssigneeId is null)
        {
            return;
        }

        var previous = AssigneeId;
        AssigneeId = null;
        Touch(actorId, ActivityAction.Unassigned, now, new FieldChange(nameof(AssigneeId), Format(previous), null));
    }

    /// <summary>Records who deleted the task; the caller removes it. The history outlives the task.</summary>
    public void RecordDeletion(Guid actorId, DateTimeOffset now) =>
        RecordActivity(Guard.NotEmpty(actorId, "Actor"), ActivityAction.Deleted, now, new FieldChange(nameof(Title), Title, null));

    private void Touch(Guid actorId, ActivityAction action, DateTimeOffset now, params FieldChange[] changes)
    {
        UpdatedAt = now;
        RecordActivity(Guard.NotEmpty(actorId, "Actor"), action, now, changes);
    }

    private void EnsureModifiable()
    {
        if (Status == TaskItemStatus.Cancelled)
        {
            throw new DomainException("A cancelled task cannot be modified.");
        }
    }

    private static void EnsureDefined(TaskPriority priority)
    {
        if (!Enum.IsDefined(priority))
        {
            throw new DomainException("Priority is not valid.");
        }
    }

    private static void AddIfChanged(List<FieldChange> changes, string field, string? oldValue, string? newValue)
    {
        if (!string.Equals(oldValue, newValue, StringComparison.Ordinal))
        {
            changes.Add(new FieldChange(field, oldValue, newValue));
        }
    }

    private static string? Format(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? Format(Guid? id) => id?.ToString();
}