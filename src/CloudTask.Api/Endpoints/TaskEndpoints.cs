using CloudTask.Application.Common;
using CloudTask.Application.Tasks;

using Microsoft.AspNetCore.Http.HttpResults;

namespace CloudTask.Api.Endpoints;

internal static class TaskEndpoints
{
    /// <summary>Mapped on the organization group, so the tenant is already resolved for every route here.</summary>
    public static RouteGroupBuilder MapTaskEndpoints(this RouteGroupBuilder organization)
    {
        // Tasks are created inside a project, but read and changed by their own id.
        organization.MapPost("/projects/{projectId:guid}/tasks", CreateAsync)
            .AddEndpointFilter<ValidationFilter<CreateTaskRequest>>()
            .WithTags("Tasks")
            .WithName("CreateTask");

        var tasks = organization.MapGroup("/tasks").WithTags("Tasks");

        tasks.MapGet("/", ListAsync)
            .AddEndpointFilter<ValidationFilter<ListTasksQuery>>()
            .WithName("ListTasks");

        tasks.MapGet("/{taskId:guid}", GetAsync).WithName("GetTask");

        tasks.MapPatch("/{taskId:guid}", UpdateAsync)
            .AddEndpointFilter<ValidationFilter<UpdateTaskRequest>>()
            .WithName("UpdateTask");

        tasks.MapPut("/{taskId:guid}/assignee", AssignAsync)
            .AddEndpointFilter<ValidationFilter<AssignTaskRequest>>()
            .WithName("AssignTask");

        tasks.MapDelete("/{taskId:guid}", DeleteAsync).WithName("DeleteTask");

        return organization;
    }

    private static async Task<Created<TaskResponse>> CreateAsync(
        Guid orgId, Guid projectId, CreateTaskRequest request, CreateTaskHandler handler, CancellationToken cancellationToken)
    {
        var task = await handler.HandleAsync(projectId, request, cancellationToken);
        return TypedResults.Created($"/api/v1/organizations/{orgId}/tasks/{task.Id}", task);
    }

    private static async Task<Ok<PagedResponse<TaskResponse>>> ListAsync(
        [AsParameters] ListTasksQuery query, ListTasksHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));

    private static async Task<Ok<TaskResponse>> GetAsync(Guid taskId, GetTaskHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(taskId, cancellationToken));

    private static async Task<Ok<TaskResponse>> UpdateAsync(
        Guid taskId, UpdateTaskRequest request, UpdateTaskHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(taskId, request, cancellationToken));

    private static async Task<Ok<TaskResponse>> AssignAsync(
        Guid taskId, AssignTaskRequest request, AssignTaskHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(taskId, request, cancellationToken));

    private static async Task<NoContent> DeleteAsync(Guid taskId, DeleteTaskHandler handler, CancellationToken cancellationToken)
    {
        await handler.HandleAsync(taskId, cancellationToken);
        return TypedResults.NoContent();
    }
}