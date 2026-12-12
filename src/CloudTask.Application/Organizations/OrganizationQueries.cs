using CloudTask.Application.Abstractions;
using CloudTask.Application.Common;
using CloudTask.Application.Tenancy;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.Application.Organizations;

/// <summary>Organizations the caller belongs to. Runs before any tenant is chosen.</summary>
public sealed class ListMyOrganizationsHandler(IAppDbContext db)
{
    public async Task<IReadOnlyList<OrganizationResponse>> HandleAsync(Guid userId, CancellationToken cancellationToken) =>
        // Deliberate tenant-filter bypass, narrowed to the caller's own memberships.
        // Sort on columns before projecting: EF cannot translate ordering by a record built in the projection.
        await (
            from membership in db.Memberships.IgnoreQueryFilters([TenantFilters.Name])
            join organization in db.Organizations on membership.OrganizationId equals organization.Id
            where membership.UserId == userId
            orderby organization.Name
            select new OrganizationResponse(organization.Id, organization.Name, organization.Slug, organization.CreatedAt, membership.Role))
            .ToListAsync(cancellationToken);
}

public sealed class GetOrganizationHandler(IAppDbContext db, ITenantContext tenant)
{
    public async Task<OrganizationResponse> HandleAsync(CancellationToken cancellationToken)
    {
        var current = tenant.EnsureResolved();
        var organization = await db.Organizations.AsNoTracking()
            .SingleOrDefaultAsync(o => o.Id == current.OrganizationId, cancellationToken)
            ?? throw new NotFoundException("Organization not found.");

        return OrganizationResponse.From(organization, current.Role);
    }
}

public sealed class ListMembersHandler(IAppDbContext db, ITenantContext tenant)
{
    public async Task<IReadOnlyList<MemberResponse>> HandleAsync(CancellationToken cancellationToken)
    {
        tenant.EnsureResolved();

        // Memberships are tenant-filtered; users are global, joined only through this organization's memberships.
        return await (
            from membership in db.Memberships
            join user in db.Users on membership.UserId equals user.Id
            orderby membership.Role descending, user.DisplayName
            select new MemberResponse(user.Id, user.Email, user.DisplayName, membership.Role, membership.JoinedAt))
            .ToListAsync(cancellationToken);
    }
}