using CloudTask.Domain.Common;

namespace CloudTask.Domain.ActivityLog;

/// <summary>
/// Base class for tenant data whose changes are recorded in the activity log.
/// Each state-changing method records an <see cref="ActivityEntry"/>; infrastructure saves the
/// pending entries in the same database transaction as the change (a simplified form of domain events).
/// </summary>
public abstract class TrackedTenantEntity : Entity, ITenantOwned
{
    private readonly List<ActivityEntry> _pendingActivity = [];

    protected TrackedTenantEntity(Guid organizationId)
    {
        OrganizationId = Guard.NotEmpty(organizationId, "Organization");
    }

    public Guid OrganizationId { get; private set; }

    /// <summary>Activity recorded since the entity was loaded or last saved.</summary>
    public IReadOnlyCollection<ActivityEntry> PendingActivity => _pendingActivity;

    protected abstract ActivityEntityType ActivityEntityType { get; }

    public void ClearPendingActivity() => _pendingActivity.Clear();

    protected void RecordActivity(Guid actorId, ActivityAction action, DateTimeOffset now, params FieldChange[] changes) =>
        _pendingActivity.Add(new ActivityEntry(OrganizationId, actorId, ActivityEntityType, Id, action, changes, now));
}