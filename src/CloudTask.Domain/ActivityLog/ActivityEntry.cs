using CloudTask.Domain.Common;

namespace CloudTask.Domain.ActivityLog;

/// <summary>
/// Immutable record of a change: who did what to which entity, and the old and new values.
/// Entries are created by the entities themselves (see <see cref="TrackedTenantEntity"/>),
/// so a change and its history cannot drift apart.
/// </summary>
public sealed class ActivityEntry : Entity, ITenantOwned
{
    internal ActivityEntry(
        Guid organizationId,
        Guid actorId,
        ActivityEntityType entityType,
        Guid entityId,
        ActivityAction action,
        IEnumerable<FieldChange> changes,
        DateTimeOffset occurredAt)
    {
        OrganizationId = Guard.NotEmpty(organizationId, "Organization");
        ActorId = Guard.NotEmpty(actorId, "Actor");
        EntityType = entityType;
        EntityId = entityId;
        Action = action;
        Changes = [.. changes];
        OccurredAt = occurredAt;
    }

    /// <summary>Used by EF Core when loading from the database.</summary>
    private ActivityEntry()
    {
        Changes = [];
    }

    public Guid OrganizationId { get; private set; }

    public Guid ActorId { get; private set; }

    public ActivityEntityType EntityType { get; private set; }

    public Guid EntityId { get; private set; }

    public ActivityAction Action { get; private set; }

    /// <summary>The fields that changed. Stored as a single <c>jsonb</c> column.</summary>
    public IReadOnlyList<FieldChange> Changes { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }
}