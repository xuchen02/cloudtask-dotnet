namespace CloudTask.Domain.ActivityLog;

public enum ActivityEntityType
{
    Project = 0,
    Task = 1,
}

public enum ActivityAction
{
    Created = 0,
    Updated = 1,
    StatusChanged = 2,
    Assigned = 3,
    Unassigned = 4,
    Archived = 5,
    Deleted = 6,
}

/// <summary>One field that changed, with values rendered as invariant-culture text.</summary>
public sealed record FieldChange(string Field, string? OldValue, string? NewValue);