using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace PeopleCore.Application.Common;

/// <summary>Standard query-string paging/sorting parameters.</summary>
public class PageQuery
{
    public const int MaxPageSize = 100;
    private int _page = 1;
    private int _pageSize = 20;

    public int Page { get => _page; set => _page = value < 1 ? 1 : value; }
    public int PageSize { get => _pageSize; set => _pageSize = value < 1 ? 20 : Math.Min(value, MaxPageSize); }
    public string? SortBy { get; set; }
    /// <summary>"asc" or "desc".</summary>
    public string? SortDirection { get; set; }

    public bool Descending => string.Equals(SortDirection, "desc", StringComparison.OrdinalIgnoreCase);
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => PageSize == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);
    public bool HasNextPage => Page < TotalPages;
}

public static class QueryableExtensions
{
    public static async Task<PagedResult<T>> ToPagedResultAsync<T>(this IQueryable<T> query, int page, int pageSize, CancellationToken ct)
    {
        var total = await query.CountAsync(ct);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<T>(items, page, pageSize, total);
    }

    /// <summary>Applies a whitelisted sort. Unknown sort fields fall back to <paramref name="defaultKey"/>,
    /// so callers can never sort by arbitrary (possibly sensitive) columns.</summary>
    public static IQueryable<T> ApplySort<T>(this IQueryable<T> query, PageQuery page,
        IReadOnlyDictionary<string, Expression<Func<T, object>>> allowed, string defaultKey)
    {
        var key = page.SortBy is not null && allowed.ContainsKey(page.SortBy) ? page.SortBy : defaultKey;
        var selector = allowed[key];
        return page.Descending ? query.OrderByDescending(selector) : query.OrderBy(selector);
    }
}
