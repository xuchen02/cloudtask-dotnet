using System.Security.Claims;

using CloudTask.Api.Auth;
using CloudTask.Application.Organizations;
using CloudTask.Domain.Organizations;

using Microsoft.AspNetCore.Http.HttpResults;

namespace CloudTask.Api.Endpoints;

internal static class OrganizationEndpoints
{
    public static IEndpointRouteBuilder MapOrganizationEndpoints(this IEndpointRouteBuilder app)
    {
        var organizations = app.MapGroup("/api/v1/organizations").WithTags("Organizations");

        organizations.MapPost("/", CreateAsync)
            .Validate<CreateOrganizationRequest>()
            .WithName("CreateOrganization");

        organizations.MapGet("/", ListMineAsync).WithName("ListMyOrganizations");

        // Everything under {orgId} needs a membership there (Viewer at least): the policy resolves the tenant,
        // and non-members get 404 before any filter or handler runs (OrganizationPolicies).
        var organization = organizations.MapGroup($"/{{{OrganizationPolicies.RouteParameter}:guid}}")
            .RequireOrganizationRole(Role.Viewer);

        organization.MapGet("/", GetAsync).WithName("GetOrganization");

        organization.MapPatch("/", UpdateAsync)
            .Validate<UpdateOrganizationRequest>()
            .RequireOrganizationRole(Role.Admin).WithName("UpdateOrganization");

        organization.MapDelete("/", DeleteAsync).RequireOrganizationRole(Role.Owner).WithName("DeleteOrganization");

        organization.MapProjectEndpoints();
        organization.MapTaskEndpoints();
        organization.MapActivityEndpoints();

        var members = organization.MapGroup("/members").WithTags("Members");

        members.MapGet("/", ListMembersAsync).WithName("ListMembers");

        members.MapPost("/", AddMemberAsync)
            .Validate<AddMemberRequest>()
            .RequireOrganizationRole(Role.Admin).WithName("AddMember");

        members.MapPatch("/{userId:guid}", ChangeRoleAsync)
            .Validate<ChangeMemberRoleRequest>()
            .RequireOrganizationRole(Role.Admin).WithName("ChangeMemberRole");

        members.MapDelete("/{userId:guid}", RemoveMemberAsync).RequireOrganizationRole(Role.Admin).WithName("RemoveMember");

        return app;
    }

    private static async Task<Created<OrganizationResponse>> CreateAsync(
        CreateOrganizationRequest request, ClaimsPrincipal user, CreateOrganizationHandler handler, CancellationToken cancellationToken)
    {
        var organization = await handler.HandleAsync(user.GetUserId(), request, cancellationToken);
        return TypedResults.Created($"/api/v1/organizations/{organization.Id}", organization);
    }

    private static async Task<Ok<IReadOnlyList<OrganizationResponse>>> ListMineAsync(
        ClaimsPrincipal user, ListMyOrganizationsHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(user.GetUserId(), cancellationToken));

    private static async Task<Ok<OrganizationResponse>> GetAsync(GetOrganizationHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(cancellationToken));

    private static async Task<Ok<OrganizationResponse>> UpdateAsync(
        UpdateOrganizationRequest request, UpdateOrganizationHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(request, cancellationToken));

    private static async Task<NoContent> DeleteAsync(DeleteOrganizationHandler handler, CancellationToken cancellationToken)
    {
        await handler.HandleAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<IReadOnlyList<MemberResponse>>> ListMembersAsync(ListMembersHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(cancellationToken));

    private static async Task<Created<MemberResponse>> AddMemberAsync(
        Guid orgId, AddMemberRequest request, AddMemberHandler handler, CancellationToken cancellationToken)
    {
        var member = await handler.HandleAsync(request, cancellationToken);
        return TypedResults.Created($"/api/v1/organizations/{orgId}/members/{member.UserId}", member);
    }

    private static async Task<Ok<MemberResponse>> ChangeRoleAsync(
        Guid userId, ChangeMemberRoleRequest request, ChangeMemberRoleHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(userId, request, cancellationToken));

    private static async Task<NoContent> RemoveMemberAsync(Guid userId, RemoveMemberHandler handler, CancellationToken cancellationToken)
    {
        await handler.HandleAsync(userId, cancellationToken);
        return TypedResults.NoContent();
    }
}