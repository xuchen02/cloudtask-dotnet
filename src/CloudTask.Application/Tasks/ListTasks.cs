using System.Linq.Expressions;

using CloudTask.Application.Abstractions;
using CloudTask.Application.Common;
using CloudTask.Application.Tenancy;
using CloudTask.Domain.Tasks;

using FluentValidation;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.Application.Tasks;

/// <summary>
/// Query string of <c>GET /tasks</c> (FR-9). <c>status</c> and <c>priority</c> may be repeated
/// (any of them matches); all other filters are combined with AND.
/// </summary>
public sealed record ListTasksQuery(
    Guid? ProjectId,
    TaskItemStatus[]? Status,
    TaskPriority[]? Priority,
    string? AssigneeId,
    DateOnly? DueFrom,
    DateOnly? DueTo,
    string? Search,
    string? Sort,
    int? Page,
    int? PageSize)
{
    /// <summary><c>assigneeId=me</c>: tasks assigned to the caller.</summary>
    public const string Me = "me";

    /// <summary><c>assigneeId=none</c>: unassigned tasks.</summary>
    public const string Nobody = "none";

    public const int SearchMaxLength = 100;
}

public sealed class ListTasksValidator : AbstractValidator<ListTasksQuery>
{
    public ListTasksValidator()
    {
        RuleForEach(q => q.Status).IsInEnum().OverridePropertyName("status");
        RuleForEach(q => q.Priority).IsInEnum().OverridePropertyName("priority");
        RuleFor(q => q.AssigneeId)
            .Must(a => a is null or ListTasksQuery.Me or ListTasksQuery.Nobody || Guid.TryParse(a, out _))
            .WithMessage("'assigneeId' must be a user id, 'me' or 'none'.");
        RuleFor(q => q.DueTo)
            .GreaterThanOrEqualTo(q => q.DueFrom).When(q => q.DueFrom is not null && q.DueTo is not null)
            .WithMessage("'dueTo' must not be before 'dueFrom'.");
        RuleFor(q => q.Search).MaximumLength(ListTasksQuery.SearchMaxLength);
        RuleFor(q => q.Sort)
            .Must(sort => TaskSort.TryParse(sort, out _))
            .WithMessage($"'sort' is a comma-separated list of {string.Join(", ", TaskSort.Fields)}, each optionally prefixed with '-' (descending), without repeats.");
        this.AddPagingRules(q => q.Page, q => q.PageSize);
    }
}

public sealed class ListTasksHandler(IAppDbContext db, ITenantContext tenant)
{
    public async Task<PagedResponse<TaskResponse>> HandleAsync(ListTasksQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        tenant.EnsureResolved();

        var tasks = db.Tasks.AsNoTracking();

        if (query.ProjectId is { } projectId)
        {
            tasks = tasks.Where(t => t.ProjectId == projectId);
        }

        if (query.Status is { Length: > 0 } statuses)
        {
            tasks = tasks.Where(t => statuses.Contains(t.Status));
        }

        if (query.Priority is { Length: > 0 } priorities)
        {
            tasks = tasks.Where(t => priorities.Contains(t.Priority));
        }

        switch (query.AssigneeId)
        {
            case null:
                break;
            case ListTasksQuery.Nobody:
                tasks = tasks.Where(t => t.AssigneeId == null);
                break;
            default:
                var assigneeId = query.AssigneeId == ListTasksQuery.Me ? tenant.UserId : Guid.Parse(query.AssigneeId);
                tasks = tasks.Where(t => t.AssigneeId == assigneeId);
                break;
        }

        if (query.DueFrom is { } dueFrom)
        {
            tasks = tasks.Where(t => t.DueDate >= dueFrom);
        }

        if (query.DueTo is { } dueTo)
        {
            tasks = tasks.Where(t => t.DueDate <= dueTo);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            // Case-insensitive "contains" on title and description, translated to SQL lower(...).
            // The term is sent as a query parameter (never concatenated into SQL) and EF escapes
            // LIKE wildcards such as % and _, so they match literally.
            var term = query.Search.Trim().ToLowerInvariant();
            // ToLower() here is translated to PostgreSQL lower() and never runs in .NET, so the
            // culture analyzers do not apply. ToLowerInvariant() and the StringComparison
            // overloads cannot be translated by Npgsql (verified: they fail with a 500).
#pragma warning disable CA1304, CA1311, CA1862
            tasks = tasks.Where(t => t.Title.ToLower().Contains(term)
                || (t.Description != null && t.Description.ToLower().Contains(term)));
#pragma warning restore CA1304, CA1311, CA1862
        }

        if (!TaskSort.TryParse(query.Sort, out var sortKeys))
        {
            throw new ArgumentException("The sort parameter should have been validated.", nameof(query));
        }

        return await TaskSort.Apply(tasks, sortKeys)
            .Select(t => new TaskRow(t, EF.Property<uint>(t, TaskVersion.PropertyName)))
            .ToPagedAsync(query.Page, query.PageSize, row => TaskResponse.From(row.Task, row.Version), cancellationToken);
    }
}

/// <summary>A task and its version (xmin) as read by SQL; turned into a response after paging.</summary>
internal sealed record TaskRow(TaskItem Task, uint Version);

/// <summary>
/// The <c>sort</c> parameter: e.g. <c>dueDate,-priority</c>. Only known fields are accepted, so a
/// client can never order by an arbitrary column. The id is always the last key, which keeps paging
/// stable when sort values tie.
/// </summary>
public static class TaskSort
{
    public const string Default = "-createdAt";

    public static IReadOnlyList<string> Fields { get; } = ["createdAt", "updatedAt", "dueDate", "priority", "status", "title"];

    public static bool TryParse(string? sort, out IReadOnlyList<(string Field, bool Descending)> keys)
    {
        var parsed = new List<(string Field, bool Descending)>();
        keys = parsed;

        foreach (var part in (string.IsNullOrWhiteSpace(sort) ? Default : sort).Split(','))
        {
            var token = part.Trim();
            var descending = token.StartsWith('-');
            var name = descending ? token[1..] : token;
            var field = Fields.FirstOrDefault(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase));

            if (field is null || parsed.Exists(k => k.Field == field))
            {
                return false;
            }

            parsed.Add((field, descending));
        }

        return true;
    }

    public static IOrderedQueryable<TaskItem> Apply(IQueryable<TaskItem> tasks, IReadOnlyList<(string Field, bool Descending)> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        IOrderedQueryable<TaskItem>? ordered = null;

        foreach (var (field, descending) in keys)
        {
            ordered = field switch
            {
                "createdAt" => By(tasks, ordered, t => t.CreatedAt, descending),
                "updatedAt" => By(tasks, ordered, t => t.UpdatedAt, descending),
                // Tasks without a due date go last in both directions.
                "dueDate" => By(tasks, By(tasks, ordered, t => t.DueDate == null, false), t => t.DueDate, descending),
                "priority" => By(tasks, ordered, t => t.Priority, descending), // stored as numbers: Low < … < Critical
                "status" => By(tasks, ordered, t => t.Status, descending),
                "title" => By(tasks, ordered, t => t.Title, descending),
                _ => throw new ArgumentOutOfRangeException(nameof(keys), field, "Unknown sort field."),
            };
        }

        return By(tasks, ordered, t => t.Id, false);
    }

    private static IOrderedQueryable<TaskItem> By<TKey>(
        IQueryable<TaskItem> source, IOrderedQueryable<TaskItem>? ordered, Expression<Func<TaskItem, TKey>> key, bool descending) =>
        ordered is null
            ? (descending ? source.OrderByDescending(key) : source.OrderBy(key))
            : (descending ? ordered.ThenByDescending(key) : ordered.ThenBy(key));
}