using CloudTask.Application.Abstractions;
using CloudTask.Application.Common;
using CloudTask.Application.Tenancy;
using CloudTask.Domain.Organizations;

using FluentValidation;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.Application.Organizations;

public sealed record CreateOrganizationRequest(string Name, string Slug);

public sealed class CreateOrganizationValidator : AbstractValidator<CreateOrganizationRequest>
{
    public CreateOrganizationValidator()
    {
        RuleFor(r => r.Name).NotEmpty().MaximumLength(Organization.NameMaxLength);
        RuleFor(r => r.Slug)
            .NotEmpty()
            .Length(Organization.SlugMinLength, Organization.SlugMaxLength)
            .Matches("^[a-z0-9]+(?:-[a-z0-9]+)*$")
            .WithMessage("Use lower-case letters, digits and single hyphens, e.g. 'acme-corp'.");
    }
}

public sealed class CreateOrganizationHandler(IAppDbContext db, TenantContext tenant, TimeProvider clock)
{
    public async Task<OrganizationResponse> HandleAsync(Guid userId, CreateOrganizationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (await db.Organizations.AnyAsync(o => o.Slug == request.Slug, cancellationToken))
        {
            throw new ConflictException("An organization with this slug already exists.");
        }

        var (organization, ownerMembership) = Organization.Create(request.Name, request.Slug, userId, clock.GetUtcNow());

        // The owner membership belongs to the new organization, so this request now works inside it.
        tenant.Set(organization.Id, userId, Role.Owner);

        db.Organizations.Add(organization);
        db.Memberships.Add(ownerMembership);
        await db.SaveChangesAsync(cancellationToken);

        return OrganizationResponse.From(organization, Role.Owner);
    }
}