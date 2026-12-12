using CloudTask.Application.Abstractions;
using CloudTask.Application.Common;
using CloudTask.Application.Tenancy;
using CloudTask.Domain.Organizations;
using CloudTask.Domain.Users;

using FluentValidation;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.Application.Organizations;

public sealed record AddMemberRequest(string Email, Role Role);

public sealed class AddMemberValidator : AbstractValidator<AddMemberRequest>
{
    public AddMemberValidator()
    {
        RuleFor(r => r.Email).NotEmpty().MaximumLength(User.EmailMaxLength).EmailAddress();
        RuleFor(r => r.Role).IsInEnum().NotEqual(Role.Owner).WithMessage("Owner is assigned only when the organization is created.");
    }
}

public sealed record ChangeMemberRoleRequest(Role Role);

public sealed class ChangeMemberRoleValidator : AbstractValidator<ChangeMemberRoleRequest>
{
    public ChangeMemberRoleValidator() =>
        RuleFor(r => r.Role).IsInEnum().NotEqual(Role.Owner).WithMessage("Nobody can be promoted to Owner.");
}

/// <summary>Adds an existing user by email (Admin+; only the Owner can add Admins).</summary>
public sealed class AddMemberHandler(IAppDbContext db, ITenantContext tenant, TimeProvider clock)
{
    public async Task<MemberResponse> HandleAsync(AddMemberRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        tenant.EnsureRoleAtLeast(Role.Admin);

        if (!RolePolicy.CanAddMember(tenant.Role, request.Role))
        {
            throw new ForbiddenException($"A {tenant.Role} cannot add a member with the {request.Role} role.");
        }

        var email = User.NormalizeEmail(request.Email);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Email == email, cancellationToken)
            ?? throw new NotFoundException("No user with this email. They must register first.");

        if (await db.Memberships.AnyAsync(m => m.UserId == user.Id, cancellationToken))
        {
            throw new ConflictException("This user is already a member of the organization.");
        }

        var membership = Membership.Create(tenant.OrganizationId, user.Id, request.Role, clock.GetUtcNow());
        db.Memberships.Add(membership);
        await db.SaveChangesAsync(cancellationToken);

        return new MemberResponse(user.Id, user.Email, user.DisplayName, membership.Role, membership.JoinedAt);
    }
}

public sealed class ChangeMemberRoleHandler(IAppDbContext db, ITenantContext tenant)
{
    public async Task<MemberResponse> HandleAsync(Guid userId, ChangeMemberRoleRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        tenant.EnsureRoleAtLeast(Role.Admin);

        var membership = await FindMembershipAsync(db, userId, cancellationToken);
        if (!RolePolicy.CanChangeRole(tenant.Role, membership.Role, request.Role))
        {
            throw new ForbiddenException($"A {tenant.Role} cannot change a {membership.Role} to {request.Role}.");
        }

        membership.ChangeRole(request.Role, tenant.Role);
        await db.SaveChangesAsync(cancellationToken);

        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId, cancellationToken);
        return new MemberResponse(user.Id, user.Email, user.DisplayName, membership.Role, membership.JoinedAt);
    }

    internal static async Task<Membership> FindMembershipAsync(IAppDbContext db, Guid userId, CancellationToken cancellationToken) =>
        await db.Memberships.SingleOrDefaultAsync(m => m.UserId == userId, cancellationToken)
            ?? throw new NotFoundException("Member not found.");
}

public sealed class RemoveMemberHandler(IAppDbContext db, ITenantContext tenant)
{
    public async Task HandleAsync(Guid userId, CancellationToken cancellationToken)
    {
        tenant.EnsureRoleAtLeast(Role.Admin);

        var membership = await ChangeMemberRoleHandler.FindMembershipAsync(db, userId, cancellationToken);
        if (!RolePolicy.CanRemoveMember(tenant.Role, membership.Role))
        {
            throw new ForbiddenException($"A {tenant.Role} cannot remove a {membership.Role}.");
        }

        // The database would refuse anyway (RESTRICT); checking first gives a clear 409 instead of a 500.
        if (await db.Tasks.AnyAsync(t => t.AssigneeId == userId, cancellationToken))
        {
            throw new ConflictException("This member still has assigned tasks. Reassign or unassign them first.");
        }

        db.Memberships.Remove(membership);
        await db.SaveChangesAsync(cancellationToken);
    }
}