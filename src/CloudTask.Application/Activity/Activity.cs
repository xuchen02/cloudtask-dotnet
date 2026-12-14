using CloudTask.Application.Abstractions;
using CloudTask.Application.Common;
using CloudTask.Application.Tenancy;
using CloudTask.Domain.ActivityLog;

using FluentValidation;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.Application.Activity;

public sealed record ActivityActorResponse(Guid UserId, string DisplayName);

public sealed record ActivityResponse(
    Guid Id,
    ActivityEntityType EntityType,
    Guid EntityId,
    ActivityAction Action,
    ActivityActorResponse Actor,
    IReadOnlyList<FieldChange> Changes,
    DateTimeOffset OccurredAt);

/// <summary>Organization feed, optionally narrowed to projects or tasks.</summary>
public sealed record ListActivityQuery(ActivityEntityType? EntityType, int? Page, int? PageSize);

public sealed class ListActivityValidator : AbstractValidator<ListActivityQuery>
{
    public ListActivityValidator()
    {
        RuleFor(q => q.EntityType).IsInEnum();
        this.AddPagingRules(q => q.Page, q => q.PageSize);
    }
}

/// <summary>Paging for the history of one project or task.</summary>
public sealed record EntityActivityQuery(int? Page, int? PageSize);

public sealed class EntityActivityValidator : AbstractValidator<EntityActivityQuery>
{
    public EntityActivityValidator() => this.AddPagingRules(q => q.Page, q => q.PageSize);
}

/// <summary>Read-only access to the activity log (FR-10). Any member, Viewers included, can read it.</summary>
public sealed class ActivityHandler(IAppDbContext db, ITenantContext tenant)
{
    public Task<PagedResponse<ActivityResponse>> ListAsync(ListActivityQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        tenant.EnsureResolved();

        var entries = db.ActivityEntries.AsNoTracking();
        if (query.EntityType is { } entityType)
        {
            entries = entries.Where(a => a.EntityType == entityType);
        }

        return PageAsync(entries, query.Page, query.PageSize, cancellationToken);
    }

    /// <summary>
    /// History of one project or task. It is read from the log itself, so the history of a deleted
    /// task stays readable. Every entity's history starts with a "Created" entry, so an empty
    /// history means the entity never existed in this organization: 404.
    /// </summary>
    public async Task<PagedResponse<ActivityResponse>> ListForEntityAsync(
        ActivityEntityType entityType, Guid entityId, EntityActivityQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        tenant.EnsureResolved();

        var entries = db.ActivityEntries.AsNoTracking().Where(a => a.EntityType == entityType && a.EntityId == entityId);
        var page = await PageAsync(entries, query.Page, query.PageSize, cancellationToken);

        return page.TotalCount == 0
            ? throw new NotFoundException($"{entityType} not found.")
            : page;
    }

    /// <summary>
    /// Newest first. The id breaks ties between entries written at the same instant (one request
    /// can write several), so paging is stable; within the same millisecond UUID v7 ids are not
    /// guaranteed to follow creation order, so the order of such entries is stable but arbitrary. Actors are users, who are not tenant data: a user
    /// who has since left the organization still appears by name in its history.
    /// </summary>
    private Task<PagedResponse<ActivityResponse>> PageAsync(
        IQueryable<ActivityEntry> entries, int? page, int? pageSize, CancellationToken cancellationToken) =>
        (from entry in entries
         join user in db.Users on entry.ActorId equals user.Id
         orderby entry.OccurredAt descending, entry.Id descending
         select new ActivityResponse(
             entry.Id,
             entry.EntityType,
             entry.EntityId,
             entry.Action,
             new ActivityActorResponse(user.Id, user.DisplayName),
             entry.Changes,
             entry.OccurredAt))
        .ToPagedAsync(page, pageSize, cancellationToken);
}