using CloudTask.Api.Auth;
using CloudTask.Application.Common;
using CloudTask.Application.Tasks;
using CloudTask.Domain.Organizations;

using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace CloudTask.Api.Endpoints;

internal static class TaskEndpoints
{
    /// <summary>Mapped on the organization group, so the tenant is already resolved for every route here.</summary>
    public static RouteGroupBuilder MapTaskEndpoints(this RouteGroupBuilder organization)
    {
        // Tasks are created inside a project, but read and changed by their own id.
        organization.MapPost("/projects/{projectId:guid}/tasks", CreateAsync)
            .Validate<CreateTaskRequest>()
            .WithTags("Tasks")
            .RequireOrganizationRole(Role.Member).WithName("CreateTask");

        var tasks = organization.MapGroup("/tasks").WithTags("Tasks");

        tasks.MapGet("/", ListAsync)
            .Validate<ListTasksQuery>()
            .WithName("ListTasks");

        tasks.MapGet("/{taskId:guid}", GetAsync).WithName("GetTask");

        tasks.MapPatch("/{taskId:guid}", UpdateAsync)
            .Validate<UpdateTaskRequest>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .RequireOrganizationRole(Role.Member).WithName("UpdateTask");

        tasks.MapPut("/{taskId:guid}/assignee", AssignAsync)
            .Validate<AssignTaskRequest>()
            .RequireOrganizationRole(Role.Member).WithName("AssignTask");

        tasks.MapDelete("/{taskId:guid}", DeleteAsync).RequireOrganizationRole(Role.Admin).WithName("DeleteTask");

        return organization;
    }

    private static async Task<Created<TaskResponse>> CreateAsync(
        Guid orgId, Guid projectId, CreateTaskRequest request, CreateTaskHandler handler, HttpContext httpContext, CancellationToken cancellationToken)
    {
        var task = await handler.HandleAsync(projectId, request, cancellationToken);
        WithETag(httpContext, task);
        return TypedResults.Created($"/api/v1/organizations/{orgId}/tasks/{task.Id}", task);
    }

    private static async Task<Ok<PagedResponse<TaskResponse>>> ListAsync(
        [AsParameters] ListTasksQuery query, ListTasksHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));

    private static async Task<Ok<TaskResponse>> GetAsync(
        Guid taskId, GetTaskHandler handler, HttpContext httpContext, CancellationToken cancellationToken) =>
        TypedResults.Ok(WithETag(httpContext, await handler.HandleAsync(taskId, cancellationToken)));

    /// <summary>Optimistic concurrency: the client must send the version it last saw (NFR-5).</summary>
    private static async Task<Ok<TaskResponse>> UpdateAsync(
        Guid taskId,
        UpdateTaskRequest request,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        UpdateTaskHandler handler,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        TypedResults.Ok(WithETag(httpContext, await handler.HandleAsync(taskId, request, ifMatch, cancellationToken)));

    private static async Task<Ok<TaskResponse>> AssignAsync(
        Guid taskId, AssignTaskRequest request, AssignTaskHandler handler, HttpContext httpContext, CancellationToken cancellationToken) =>
        TypedResults.Ok(WithETag(httpContext, await handler.HandleAsync(taskId, request, cancellationToken)));

    /// <summary>The version also goes in the standard ETag header, ready to be sent back as If-Match.</summary>
    private static TaskResponse WithETag(HttpContext httpContext, TaskResponse task)
    {
        httpContext.Response.Headers.ETag = TaskVersion.ToETag(task.Version);
        return task;
    }

    private static async Task<NoContent> DeleteAsync(Guid taskId, DeleteTaskHandler handler, CancellationToken cancellationToken)
    {
        await handler.HandleAsync(taskId, cancellationToken);
        return TypedResults.NoContent();
    }
}