using CloudTask.Domain.Organizations;
using CloudTask.Domain.Projects;

namespace CloudTask.UnitTests.Domain;

internal static class TestData
{
    public static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset Later = Now.AddHours(1);

    public static Guid NewId() => Guid.CreateVersion7();

    public static Project NewProject(Guid? organizationId = null) =>
        Project.Create(organizationId ?? NewId(), "Website relaunch", null, NewId(), Now);

    public static Membership NewMembership(Guid organizationId, Role role = Role.Member) =>
        Membership.Create(organizationId, NewId(), role, Now);
}