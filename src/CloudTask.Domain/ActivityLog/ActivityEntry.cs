using CloudTask.Domain.Common;

namespace CloudTask.Domain.ActivityLog;

/// <summary>
/// Immutable record of a change: who did what to which entity, and the old and new values.
/// Entries are created by the entities themselves (see <see cref="TrackedTenantEntity"/>),
/// so a change and its history cannot drift apart.
/// </summary>
public sealed class ActivityEntry : Entity, ITenantOwned
{
    private readonly List<FieldChange> _changes;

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
        _changes = [.. changes];
        OccurredAt = occurredAt;
    }

    public Guid OrganizationId { get; private set; }

    public Guid ActorId { get; private set; }

    public ActivityEntityType EntityType { get; private set; }

    public Guid EntityId { get; private set; }

    public ActivityAction Action { get; private set; }

    public IReadOnlyList<FieldChange> Changes => _changes;

    public DateTimeOffset OccurredAt { get; private set; }
}