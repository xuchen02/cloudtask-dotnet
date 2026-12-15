using CloudTask.Api.Auth;
using CloudTask.Application.Common;
using CloudTask.Application.Projects;
using CloudTask.Domain.Organizations;

using Microsoft.AspNetCore.Http.HttpResults;

namespace CloudTask.Api.Endpoints;

internal static class ProjectEndpoints
{
    /// <summary>Mapped on the organization group, so the tenant is already resolved for every route here.</summary>
    public static RouteGroupBuilder MapProjectEndpoints(this RouteGroupBuilder organization)
    {
        var projects = organization.MapGroup("/projects").WithTags("Projects");

        projects.MapGet("/", ListAsync)
            .Validate<ListProjectsQuery>()
            .WithName("ListProjects");

        projects.MapPost("/", CreateAsync)
            .Validate<ProjectDetailsRequest>()
            .RequireOrganizationRole(Role.Member).WithName("CreateProject");

        projects.MapGet("/{projectId:guid}", GetAsync).WithName("GetProject");

        projects.MapPatch("/{projectId:guid}", UpdateAsync)
            .Validate<ProjectDetailsRequest>()
            .RequireOrganizationRole(Role.Member).WithName("UpdateProject");

        projects.MapPost("/{projectId:guid}/archive", ArchiveAsync).RequireOrganizationRole(Role.Admin).WithName("ArchiveProject");

        return organization;
    }

    private static async Task<Ok<PagedResponse<ProjectResponse>>> ListAsync(
        [AsParameters] ListProjectsQuery query, ListProjectsHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));

    private static async Task<Created<ProjectResponse>> CreateAsync(
        Guid orgId, ProjectDetailsRequest request, CreateProjectHandler handler, CancellationToken cancellationToken)
    {
        var project = await handler.HandleAsync(request, cancellationToken);
        return TypedResults.Created($"/api/v1/organizations/{orgId}/projects/{project.Id}", project);
    }

    private static async Task<Ok<ProjectResponse>> GetAsync(
        Guid projectId, GetProjectHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(projectId, cancellationToken));

    private static async Task<Ok<ProjectResponse>> UpdateAsync(
        Guid projectId, ProjectDetailsRequest request, UpdateProjectHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(projectId, request, cancellationToken));

    private static async Task<NoContent> ArchiveAsync(Guid projectId, ArchiveProjectHandler handler, CancellationToken cancellationToken)
    {
        await handler.HandleAsync(projectId, cancellationToken);
        return TypedResults.NoContent();
    }
}