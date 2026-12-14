using System.Security.Claims;

using CloudTask.Api.Auth;
using CloudTask.Api.Tenancy;
using CloudTask.Application.Organizations;

using Microsoft.AspNetCore.Http.HttpResults;

namespace CloudTask.Api.Endpoints;

internal static class OrganizationEndpoints
{
    public static IEndpointRouteBuilder MapOrganizationEndpoints(this IEndpointRouteBuilder app)
    {
        var organizations = app.MapGroup("/api/v1/organizations").WithTags("Organizations");

        organizations.MapPost("/", CreateAsync)
            .AddEndpointFilter<ValidationFilter<CreateOrganizationRequest>>()
            .WithName("CreateOrganization");

        organizations.MapGet("/", ListMineAsync).WithName("ListMyOrganizations");

        // Everything under {orgId} runs inside that tenant; non-members get 404 before any handler runs.
        var organization = organizations.MapGroup($"/{{{TenantResolutionFilter.RouteParameter}:guid}}")
            .AddEndpointFilter<TenantResolutionFilter>();

        organization.MapGet("/", GetAsync).WithName("GetOrganization");

        organization.MapPatch("/", UpdateAsync)
            .AddEndpointFilter<ValidationFilter<UpdateOrganizationRequest>>()
            .WithName("UpdateOrganization");

        organization.MapDelete("/", DeleteAsync).WithName("DeleteOrganization");

        organization.MapProjectEndpoints();
        organization.MapTaskEndpoints();
        organization.MapActivityEndpoints();

        var members = organization.MapGroup("/members").WithTags("Members");

        members.MapGet("/", ListMembersAsync).WithName("ListMembers");

        members.MapPost("/", AddMemberAsync)
            .AddEndpointFilter<ValidationFilter<AddMemberRequest>>()
            .WithName("AddMember");

        members.MapPatch("/{userId:guid}", ChangeRoleAsync)
            .AddEndpointFilter<ValidationFilter<ChangeMemberRoleRequest>>()
            .WithName("ChangeMemberRole");

        members.MapDelete("/{userId:guid}", RemoveMemberAsync).WithName("RemoveMember");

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