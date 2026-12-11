using CloudTask.Domain.Organizations;

namespace CloudTask.Application.Tenancy;

/// <summary>
/// The organization (tenant) the current request works in, and the caller's role there.
/// Resolved once per request from the route and the caller's membership.
/// Until it is resolved, the data layer returns no tenant data and refuses tenant writes (fail closed).
/// </summary>
public interface ITenantContext
{
    bool IsResolved { get; }

    /// <summary>The current organization; <see cref="Guid.Empty"/> while unresolved.</summary>
    Guid OrganizationId { get; }

    Guid UserId { get; }

    Role Role { get; }
}