using System.Text.Json.Serialization;

using CloudTask.Application.Abstractions;
using CloudTask.Application.Common;
using CloudTask.Application.Tenancy;
using CloudTask.Domain.Organizations;
using CloudTask.Domain.Projects;
using CloudTask.Domain.Tasks;

using FluentValidation;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.Application.Tasks;

public sealed record TaskResponse(
    Guid Id,
    Guid ProjectId,
    string Title,
    string? Description,
    TaskItemStatus Status,
    TaskPriority Priority,
    Guid? AssigneeId,
    DateOnly? DueDate,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string Version)
{
    public static TaskResponse From(TaskItem task, uint version) => new(
        task.Id, task.ProjectId, task.Title, task.Description, task.Status, task.Priority,
        task.AssigneeId, task.DueDate, task.CreatedAt, task.UpdatedAt, TaskVersion.Format(version));
}

public sealed record CreateTaskRequest(string Title, string? Description, TaskPriority? Priority, DateOnly? DueDate);

public sealed class CreateTaskValidator : AbstractValidator<CreateTaskRequest>
{
    public CreateTaskValidator()
    {
        RuleFor(r => r.Title).NotEmpty().MaximumLength(TaskItem.TitleMaxLength);
        RuleFor(r => r.Description).MaximumLength(TaskItem.DescriptionMaxLength);
        RuleFor(r => r.Priority).IsInEnum();
    }
}

/// <summary>
/// Partial update: only the fields present in the body change. <c>description</c> and
/// <c>dueDate</c> may be sent as <c>null</c> to clear them; <c>status</c> follows the lifecycle rules.
/// </summary>
public sealed record UpdateTaskRequest(
    PatchField<string> Title,
    PatchField<string?> Description,
    PatchField<TaskPriority> Priority,
    PatchField<DateOnly?> DueDate,
    PatchField<TaskItemStatus> Status)
{
    [JsonIgnore] // computed, not part of the request body
    public bool ChangesDetails => Title.IsSet || Description.IsSet || Priority.IsSet || DueDate.IsSet;
}

public sealed class UpdateTaskValidator : AbstractValidator<UpdateTaskRequest>
{
    public UpdateTaskValidator()
    {
        RuleFor(r => r.Title.Value).NotEmpty().MaximumLength(TaskItem.TitleMaxLength)
            .When(r => r.Title.IsSet).OverridePropertyName("title");
        RuleFor(r => r.Description.Value).MaximumLength(TaskItem.DescriptionMaxLength)
            .When(r => r.Description.IsSet).OverridePropertyName("description");
        RuleFor(r => r.Priority.Value).IsInEnum()
            .When(r => r.Priority.IsSet).OverridePropertyName("priority");
        RuleFor(r => r.Status.Value).IsInEnum()
            .When(r => r.Status.IsSet).OverridePropertyName("status");
    }
}

public sealed class CreateTaskHandler(IAppDbContext db, ITenantContext tenant, TimeProvider clock)
{
    public async Task<TaskResponse> HandleAsync(Guid projectId, CreateTaskRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        tenant.EnsureRoleAtLeast(Role.Member);

        var project = await db.Projects.AsNoTracking().SingleOrDefaultAsync(p => p.Id == projectId, cancellationToken)
            ?? throw new NotFoundException("Project not found.");
        TaskRules.EnsureProjectIsActive(project);

        var task = TaskItem.Create(
            project, request.Title, request.Description, request.Priority ?? TaskPriority.Medium, request.DueDate,
            tenant.UserId, clock.GetUtcNow());
        db.Tasks.Add(task);
        await db.SaveChangesAsync(cancellationToken);

        return TaskRules.Respond(db, task); // the version is read back from the INSERT
    }
}

public sealed class GetTaskHandler(IAppDbContext db, ITenantContext tenant)
{
    public async Task<TaskResponse> HandleAsync(Guid taskId, CancellationToken cancellationToken)
    {
        tenant.EnsureResolved();
        // Tracked (not AsNoTracking) so the version shadow property is materialized.
        return TaskRules.Respond(db, await TaskRules.FindAsync(db.Tasks, taskId, cancellationToken));
    }
}

public sealed class UpdateTaskHandler(IAppDbContext db, ITenantContext tenant, TimeProvider clock)
{
    /// <param name="ifMatch">The <c>If-Match</c> header: the version the client last saw (required).</param>
    public async Task<TaskResponse> HandleAsync(Guid taskId, UpdateTaskRequest request, string? ifMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        tenant.EnsureRoleAtLeast(Role.Member);

        var task = await TaskRules.FindAsync(db.Tasks, taskId, cancellationToken);
        await TaskRules.EnsureProjectIsActiveAsync(db, task, cancellationToken);
        TaskRules.EnsureVersionMatches(db, task, ifMatch);
        var now = clock.GetUtcNow();

        // Details first, then status: a request that edits a task and cancels it in one go must
        // not be rejected because "cancelled tasks cannot be modified".
        if (request.ChangesDetails)
        {
            task.UpdateDetails(
                request.Title.GetValueOr(task.Title),
                request.Description.GetValueOr(task.Description),
                request.Priority.GetValueOr(task.Priority),
                request.DueDate.GetValueOr(task.DueDate),
                tenant.UserId,
                now);
        }

        if (request.Status.IsSet)
        {
            task.ChangeStatus(request.Status.Value, tenant.UserId, now);
        }

        await TaskRules.SaveAsync(db, cancellationToken);
        return TaskRules.Respond(db, task);
    }
}

/// <summary>Admins delete tasks. The task's activity history is kept, ending with a "Deleted" entry.</summary>
public sealed class DeleteTaskHandler(IAppDbContext db, ITenantContext tenant, TimeProvider clock)
{
    public async Task HandleAsync(Guid taskId, CancellationToken cancellationToken)
    {
        tenant.EnsureRoleAtLeast(Role.Admin);

        var task = await TaskRules.FindAsync(db.Tasks, taskId, cancellationToken);
        await TaskRules.EnsureProjectIsActiveAsync(db, task, cancellationToken);

        task.RecordDeletion(tenant.UserId, clock.GetUtcNow());
        db.Tasks.Remove(task);
        await TaskRules.SaveAsync(db, cancellationToken);
    }
}

internal static class TaskRules
{
    /// <summary>Other organizations' tasks are hidden by the tenant filter, so they are "not found".</summary>
    public static async Task<TaskItem> FindAsync(IQueryable<TaskItem> tasks, Guid taskId, CancellationToken cancellationToken) =>
        await tasks.SingleOrDefaultAsync(t => t.Id == taskId, cancellationToken)
            ?? throw new NotFoundException("Task not found.");

    /// <summary>An archived project is read-only, and so are its tasks.</summary>
    public static async Task EnsureProjectIsActiveAsync(IAppDbContext db, TaskItem task, CancellationToken cancellationToken)
    {
        var archived = await db.Projects.Where(p => p.Id == task.ProjectId).Select(p => p.IsArchived).SingleAsync(cancellationToken);
        if (archived)
        {
            throw new ConflictException("The task's project is archived and cannot be modified.");
        }
    }

    public static TaskResponse Respond(IAppDbContext db, TaskItem task) =>
        TaskResponse.From(task, db.Entry(task).Property<uint>(TaskVersion.PropertyName).CurrentValue);

    /// <summary>
    /// First check of optimistic concurrency: the version the client saw must be the one we just
    /// loaded. The second check is automatic: the version is a concurrency token, so EF issues
    /// <c>UPDATE … WHERE xmin = &lt;loaded version&gt;</c>, which fails if another request wrote the
    /// row after our read (see <see cref="SaveAsync"/>).
    /// </summary>
    public static void EnsureVersionMatches(IAppDbContext db, TaskItem task, string? ifMatch)
    {
        if (string.IsNullOrWhiteSpace(ifMatch))
        {
            throw new PreconditionRequiredException(
                "Send the If-Match header with the task's current version (from its ETag or \"version\").");
        }

        if (!TaskVersion.TryParseIfMatch(ifMatch, out var expected))
        {
            throw new BadRequestException("If-Match must be a task version such as \"123456\".");
        }

        var version = db.Entry(task).Property<uint>(TaskVersion.PropertyName);
        if (version.CurrentValue != expected)
        {
            throw new ConflictException(
                $"The task was changed by someone else. Reload it (current version {TaskVersion.Format(version.CurrentValue)}) and try again.");
        }
    }

    /// <summary>A concurrent change between our read and our write: answered like a stale version (409).</summary>
    public static async Task SaveAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new ConflictException("The task was changed or deleted by someone else. Reload it and try again.", exception);
        }
    }

    public static void EnsureProjectIsActive(Project project)
    {
        if (project.IsArchived)
        {
            throw new ConflictException("The project is archived and cannot be modified.");
        }
    }
}