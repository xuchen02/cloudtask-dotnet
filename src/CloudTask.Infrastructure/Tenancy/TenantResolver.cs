using CloudTask.Application.Tenancy;
using CloudTask.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.Infrastructure.Tenancy;

/// <summary>Resolves the tenant from the caller's membership in the requested organization.</summary>
internal sealed class TenantResolver(AppDbContext db, TenantContext tenantContext) : ITenantResolver
{
    public async Task<bool> TryResolveAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken)
    {
        // The tenant is not known yet, so this one lookup deliberately bypasses the tenant filter.
        // It is narrowed to the caller's own membership, so it cannot read anyone else's data.
        var membership = await db.Memberships
            .IgnoreQueryFilters([AppDbContext.TenantFilter])
            .AsNoTracking()
            .SingleOrDefaultAsync(
                m => m.OrganizationId == organizationId && m.UserId == userId,
                cancellationToken);

        if (membership is null)
        {
            return false;
        }

        tenantContext.Set(membership.OrganizationId, membership.UserId, membership.Role);
        return true;
    }
}