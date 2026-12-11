namespace CloudTask.Domain.Organizations;

/// <summary>
/// Who may manage whom inside an organization. Pure functions, so every rule is unit-tested.
/// <list type="bullet">
/// <item>Nobody can modify or remove the Owner, and nobody can be promoted to Owner.</item>
/// <item>The Owner can manage every other member.</item>
/// <item>An Admin can manage Members and Viewers, but not other Admins, and cannot create Admins.</item>
/// <item>Members and Viewers cannot manage anyone.</item>
/// </list>
/// </summary>
public static class RolePolicy
{
    public static bool CanChangeRole(Role actorRole, Role currentRole, Role newRole) =>
        newRole != Role.Owner
        && CanManage(actorRole, currentRole)
        && CanManage(actorRole, newRole);

    public static bool CanRemoveMember(Role actorRole, Role targetRole) =>
        CanManage(actorRole, targetRole);

    public static bool CanAddMember(Role actorRole, Role newMemberRole) =>
        newMemberRole != Role.Owner && CanManage(actorRole, newMemberRole);

    private static bool CanManage(Role actorRole, Role targetRole) =>
        targetRole != Role.Owner
        && (actorRole == Role.Owner || (actorRole == Role.Admin && targetRole < Role.Admin));
}