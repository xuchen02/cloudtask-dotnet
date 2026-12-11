namespace CloudTask.Domain.Tasks;

/// <summary>
/// Lifecycle of a task. Named <c>TaskItemStatus</c> to avoid confusion with
/// <see cref="System.Threading.Tasks.TaskStatus"/>.
/// </summary>
public enum TaskItemStatus
{
    Todo = 0,
    InProgress = 1,
    InReview = 2,
    Done = 3,
    Cancelled = 4,
}

public enum TaskPriority
{
    Low = 0,
    Medium = 1,
    High = 2,
    Critical = 3,
}