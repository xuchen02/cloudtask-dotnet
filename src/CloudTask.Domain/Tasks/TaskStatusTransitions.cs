namespace CloudTask.Domain.Tasks;

/// <summary>
/// Allowed status changes (a small state machine):
/// <code>
/// Todo ⇄ InProgress ⇄ InReview → Done → InProgress (reopen)
/// Todo / InProgress / InReview → Cancelled (terminal)
/// </code>
/// </summary>
public static class TaskStatusTransitions
{
    private static readonly Dictionary<TaskItemStatus, TaskItemStatus[]> Allowed = new()
    {
        [TaskItemStatus.Todo] = [TaskItemStatus.InProgress, TaskItemStatus.Cancelled],
        [TaskItemStatus.InProgress] = [TaskItemStatus.Todo, TaskItemStatus.InReview, TaskItemStatus.Cancelled],
        [TaskItemStatus.InReview] = [TaskItemStatus.InProgress, TaskItemStatus.Done, TaskItemStatus.Cancelled],
        [TaskItemStatus.Done] = [TaskItemStatus.InProgress],
        [TaskItemStatus.Cancelled] = [],
    };

    public static bool CanTransition(TaskItemStatus from, TaskItemStatus to) =>
        Allowed.TryGetValue(from, out var targets) && targets.Contains(to);

    public static IReadOnlyList<TaskItemStatus> AllowedFrom(TaskItemStatus from) =>
        Allowed.TryGetValue(from, out var targets) ? targets : [];
}