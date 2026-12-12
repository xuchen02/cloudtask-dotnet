using CloudTask.Domain.Organizations;

namespace CloudTask.Application.Organizations;

/// <summary>An organization as seen by one caller, including the caller's role in it.</summary>
public sealed record OrganizationResponse(Guid Id, string Name, string Slug, DateTimeOffset CreatedAt, Role MyRole)
{
    public static OrganizationResponse From(Organization organization, Role myRole) =>
        new(organization.Id, organization.Name, organization.Slug, organization.CreatedAt, myRole);
}

public sealed record MemberResponse(Guid UserId, string Email, string DisplayName, Role Role, DateTimeOffset JoinedAt);