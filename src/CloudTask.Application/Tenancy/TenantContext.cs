using CloudTask.Domain.Organizations;

namespace CloudTask.Application.Tenancy;

/// <summary>Scoped (one per request) implementation of <see cref="ITenantContext"/>.</summary>
public sealed class TenantContext : ITenantContext
{
    public bool IsResolved { get; private set; }

    public Guid OrganizationId { get; private set; }

    public Guid UserId { get; private set; }

    public Role Role { get; private set; }

    /// <summary>
    /// Sets the tenant for this request. A request works in exactly one organization,
    /// so switching to a different one is a programming error.
    /// </summary>
    public void Set(Guid organizationId, Guid userId, Role role)
    {
        if (organizationId == Guid.Empty || userId == Guid.Empty)
        {
            throw new ArgumentException("Organization and user are required.");
        }

        if (IsResolved && OrganizationId != organizationId)
        {
            throw new TenantIsolationException("The tenant for this request is already set to another organization.");
        }

        OrganizationId = organizationId;
        UserId = userId;
        Role = role;
        IsResolved = true;
    }
}