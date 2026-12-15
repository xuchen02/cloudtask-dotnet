using CloudTask.Application.Abstractions;
using CloudTask.Application.Common;
using CloudTask.Application.Tenancy;
using CloudTask.Domain.Common;
using CloudTask.Domain.Organizations;

using FluentValidation;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.Application.Tasks;

/// <summary>
/// <c>{ "userId": "…" }</c> assigns, <c>{ "userId": null }</c> unassigns. The field is required,
/// so an empty body cannot unassign a task by accident.
/// </summary>
public sealed record AssignTaskRequest(PatchField<Guid?> UserId);

public sealed class AssignTaskValidator : AbstractValidator<AssignTaskRequest>
{
    public AssignTaskValidator() =>
        RuleFor(r => r.UserId).Must(field => field.IsSet)
            .WithMessage("'userId' is required; send null to unassign.")
            .OverridePropertyName("userId");
}

/// <summary>Members and above (re)assign tasks, to members of the same organization only (FR-8).</summary>
public sealed class AssignTaskHandler(IAppDbContext db, ITenantContext tenant, TimeProvider clock)
{
    public async Task<TaskResponse> HandleAsync(Guid taskId, AssignTaskRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        tenant.EnsureRoleAtLeast(Role.Member);

        var task = await TaskRules.FindAsync(db.Tasks, taskId, cancellationToken);
        await TaskRules.EnsureProjectIsActiveAsync(db, task, cancellationToken);
        var now = clock.GetUtcNow();

        if (request.UserId.Value is { } userId)
        {
            // The tenant filter limits this lookup to the current organization. An unknown user and
            // a member of another organization get the same answer, so the endpoint reveals nothing
            // about who exists elsewhere.
            var assignee = await db.Memberships.SingleOrDefaultAsync(m => m.UserId == userId, cancellationToken)
                ?? throw new DomainException("The assignee must be a member of this organization.");
            task.AssignTo(assignee, tenant.UserId, now);
        }
        else
        {
            task.Unassign(tenant.UserId, now);
        }

        await TaskRules.SaveAsync(db, cancellationToken);
        return TaskRules.Respond(db, task);
    }
}