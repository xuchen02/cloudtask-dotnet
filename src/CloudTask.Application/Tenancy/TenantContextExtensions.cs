using CloudTask.Application.Common;
using CloudTask.Domain.Organizations;

namespace CloudTask.Application.Tenancy;

public static class TenantContextExtensions
{
    /// <summary>
    /// Guards use cases that run inside an organization. The tenant filter sets the context before the
    /// handler runs, so an unresolved context here is a wiring bug, never a client error.
    /// </summary>
    public static ITenantContext EnsureResolved(this ITenantContext tenant)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return tenant.IsResolved
            ? tenant
            : throw new TenantIsolationException("This use case requires a resolved organization.");
    }

    /// <summary>Throws <see cref="ForbiddenException"/> (403) unless the caller has at least <paramref name="minimum"/>.</summary>
    public static void EnsureRoleAtLeast(this ITenantContext tenant, Role minimum)
    {
        if (tenant.EnsureResolved().Role < minimum)
        {
            throw new ForbiddenException($"This action requires the {minimum} role or higher.");
        }
    }
}