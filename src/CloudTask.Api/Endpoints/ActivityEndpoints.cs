using CloudTask.Application.Activity;
using CloudTask.Application.Common;
using CloudTask.Domain.ActivityLog;

using Microsoft.AspNetCore.Http.HttpResults;

namespace CloudTask.Api.Endpoints;

internal static class ActivityEndpoints
{
    /// <summary>Mapped on the organization group, so the tenant is already resolved for every route here.</summary>
    public static RouteGroupBuilder MapActivityEndpoints(this RouteGroupBuilder organization)
    {
        organization.MapGet("/activity", ListAsync)
            .AddEndpointFilter<ValidationFilter<ListActivityQuery>>()
            .WithTags("Activity")
            .WithName("ListActivity");

        organization.MapGet("/projects/{projectId:guid}/activity", ProjectAsync)
            .AddEndpointFilter<ValidationFilter<EntityActivityQuery>>()
            .WithTags("Activity")
            .WithName("ListProjectActivity");

        organization.MapGet("/tasks/{taskId:guid}/activity", TaskAsync)
            .AddEndpointFilter<ValidationFilter<EntityActivityQuery>>()
            .WithTags("Activity")
            .WithName("ListTaskActivity");

        return organization;
    }

    private static async Task<Ok<PagedResponse<ActivityResponse>>> ListAsync(
        [AsParameters] ListActivityQuery query, ActivityHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.ListAsync(query, cancellationToken));

    private static async Task<Ok<PagedResponse<ActivityResponse>>> ProjectAsync(
        Guid projectId, [AsParameters] EntityActivityQuery query, ActivityHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.ListForEntityAsync(ActivityEntityType.Project, projectId, query, cancellationToken));

    private static async Task<Ok<PagedResponse<ActivityResponse>>> TaskAsync(
        Guid taskId, [AsParameters] EntityActivityQuery query, ActivityHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.ListForEntityAsync(ActivityEntityType.Task, taskId, query, cancellationToken));
}