using CloudTask.Application.Abstractions;
using CloudTask.Application.Common;
using CloudTask.Application.Tenancy;
using CloudTask.Domain.Organizations;

using FluentValidation;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.Application.Organizations;

public sealed record UpdateOrganizationRequest(string Name);

public sealed class UpdateOrganizationValidator : AbstractValidator<UpdateOrganizationRequest>
{
    public UpdateOrganizationValidator() => RuleFor(r => r.Name).NotEmpty().MaximumLength(Organization.NameMaxLength);
}

/// <summary>Renames the organization (Admin+). The slug is a stable identifier and does not change.</summary>
public sealed class UpdateOrganizationHandler(IAppDbContext db, ITenantContext tenant)
{
    public async Task<OrganizationResponse> HandleAsync(UpdateOrganizationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        tenant.EnsureRoleAtLeast(Role.Admin);

        var organization = await db.Organizations.SingleOrDefaultAsync(o => o.Id == tenant.OrganizationId, cancellationToken)
            ?? throw new NotFoundException("Organization not found.");

        organization.Rename(request.Name);
        await db.SaveChangesAsync(cancellationToken);

        return OrganizationResponse.From(organization, tenant.Role);
    }
}

/// <summary>Deletes the organization and all of its data (Owner only).</summary>
public sealed class DeleteOrganizationHandler(IAppDbContext db, ITenantContext tenant)
{
    public async Task HandleAsync(CancellationToken cancellationToken)
    {
        tenant.EnsureRoleAtLeast(Role.Owner);

        // Tasks first: their assignee foreign key to memberships is RESTRICT, and PostgreSQL runs a cascade as
        // separate internal statements, so deleting memberships while tasks still point at them would fail.
        // Both steps share one transaction: either the whole organization goes, or nothing does.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Tasks.ExecuteDeleteAsync(cancellationToken); // tenant filter: only this organization's tasks
        await db.Organizations
            .Where(o => o.Id == tenant.OrganizationId)
            .ExecuteDeleteAsync(cancellationToken); // cascades to memberships, projects and activity

        await transaction.CommitAsync(cancellationToken);
    }
}