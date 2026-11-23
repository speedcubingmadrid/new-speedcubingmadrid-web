namespace Ams.SharedKernel.Paging;

/// <summary>Paging parameters of admin lists: <c>page</c> is 1-based, <c>pageSize</c> defaults to 50 and is capped at 100.</summary>
public sealed record PagedQuery(int Page = 1, int PageSize = PagedQuery.DefaultPageSize)
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 100;

    /// <summary>Page clamped to at least 1.</summary>
    public int SafePage => Page < 1 ? 1 : Page;

    /// <summary>Page size clamped to 1..100 (non-positive values fall back to the default).</summary>
    public int SafePageSize => PageSize <= 0 ? DefaultPageSize : Math.Min(PageSize, MaxPageSize);

    public int Skip => (SafePage - 1) * SafePageSize;
}

/// <summary>One page of a list plus the total number of matching rows.</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);

/// <summary>Builders for <see cref="PagedResult{T}"/>.</summary>
public static class PagedResult
{
    public static PagedResult<T> Create<T>(IReadOnlyList<T> items, PagedQuery query, int total)
    {
        ArgumentNullException.ThrowIfNull(query);
        return new PagedResult<T>(items, query.SafePage, query.SafePageSize, total);
    }

    /// <summary>Pages an in-memory sequence.</summary>
    public static PagedResult<T> FromSequence<T>(IEnumerable<T> all, PagedQuery query)
    {
        ArgumentNullException.ThrowIfNull(all);
        ArgumentNullException.ThrowIfNull(query);
        var list = all as IReadOnlyList<T> ?? all.ToList();
        return Create<T>(list.Skip(query.Skip).Take(query.SafePageSize).ToList(), query, list.Count);
    }
}
