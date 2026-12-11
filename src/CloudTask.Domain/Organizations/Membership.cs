using CloudTask.Domain.Common;

namespace CloudTask.Domain.Organizations;

/// <summary>
/// Links a user to an organization with a role. The pair (OrganizationId, UserId) is unique,
/// and the membership is what grants access to a tenant's data.
/// </summary>
public sealed class Membership : ITenantOwned
{
    private Membership(Guid organizationId, Guid userId, Role role, DateTimeOffset joinedAt)
    {
        OrganizationId = Guard.NotEmpty(organizationId, "Organization");
        UserId = Guard.NotEmpty(userId, "User");
        Role = role;
        JoinedAt = joinedAt;
    }

    public Guid OrganizationId { get; private set; }

    public Guid UserId { get; private set; }

    public Role Role { get; private set; }

    public DateTimeOffset JoinedAt { get; private set; }

    /// <summary>Adds a user to an organization. Owner is only granted when the organization is created.</summary>
    public static Membership Create(Guid organizationId, Guid userId, Role role, DateTimeOffset now)
    {
        EnsureDefined(role);

        return role == Role.Owner
            ? throw new DomainException("The Owner role is assigned only when the organization is created.")
            : new Membership(organizationId, userId, role, now);
    }

    internal static Membership CreateOwner(Guid organizationId, Guid userId, DateTimeOffset now) =>
        new(organizationId, userId, Role.Owner, now);

    /// <summary>Changes the role if <paramref name="actorRole"/> is allowed to (see <see cref="RolePolicy"/>).</summary>
    public void ChangeRole(Role newRole, Role actorRole)
    {
        EnsureDefined(newRole);

        if (!RolePolicy.CanChangeRole(actorRole, Role, newRole))
        {
            throw new DomainException($"A {actorRole} cannot change a {Role} to {newRole}.");
        }

        Role = newRole;
    }

    public bool HasAtLeast(Role minimum) => Role >= minimum;

    private static void EnsureDefined(Role role)
    {
        if (!Enum.IsDefined(role))
        {
            throw new DomainException("Role is not valid.");
        }
    }
}