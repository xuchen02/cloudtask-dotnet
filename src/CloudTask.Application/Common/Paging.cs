using FluentValidation;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.Application.Common;

/// <summary>One page of results plus what a client needs to request the next one.</summary>
public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => TotalCount == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);
}

public static class Paging
{
    public const int DefaultPageSize = 20;

    /// <summary>Upper bound so one request cannot ask the database for everything (NFR-6).</summary>
    public const int MaxPageSize = 100;

    /// <summary>
    /// Runs a count and one page of <paramref name="orderedQuery"/>. The query must already have a
    /// deterministic order (ending in a unique column), or rows can repeat or vanish between pages.
    /// </summary>
    public static async Task<PagedResponse<T>> ToPagedAsync<T>(
        this IQueryable<T> orderedQuery, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(orderedQuery);
        var pageNumber = page ?? 1;
        var size = pageSize ?? DefaultPageSize;

        var total = await orderedQuery.CountAsync(cancellationToken);
        var items = await orderedQuery.Skip((pageNumber - 1) * size).Take(size).ToListAsync(cancellationToken);

        return new PagedResponse<T>(items, pageNumber, size, total);
    }

    /// <summary>
    /// Pages <paramref name="orderedQuery"/> in SQL, then maps each item in memory: for responses
    /// that need values SQL cannot format (such as a culture-invariant version string).
    /// </summary>
    public static async Task<PagedResponse<TResult>> ToPagedAsync<T, TResult>(
        this IQueryable<T> orderedQuery, int? page, int? pageSize, Func<T, TResult> map, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(map);
        var paged = await orderedQuery.ToPagedAsync(page, pageSize, cancellationToken);
        return new PagedResponse<TResult>([.. paged.Items.Select(map)], paged.Page, paged.PageSize, paged.TotalCount);
    }

    /// <summary>Shared rules for <c>page</c> / <c>pageSize</c> query parameters.</summary>
    public static void AddPagingRules<T>(this AbstractValidator<T> validator, Func<T, int?> page, Func<T, int?> pageSize)
    {
        ArgumentNullException.ThrowIfNull(validator);
        validator.RuleFor(r => page(r)).GreaterThanOrEqualTo(1).OverridePropertyName("page");
        validator.RuleFor(r => pageSize(r)).InclusiveBetween(1, MaxPageSize).OverridePropertyName("pageSize");
    }
}