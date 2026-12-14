#nullable enable
namespace NetCommerce.Kernel.Application;

/// <summary>
///     Pagination parameters for list queries.
/// </summary>
public record PagedRequest(int PageNumber = 1, int PageSize = 20)
{
    /// <summary>
    ///     Row offset for this page, clamped to [0, int.MaxValue]: raw
    ///     (PageNumber-1)*PageSize overflows int for large pages and wraps
    ///     negative, which downstream Skip() calls reject as an error.
    /// </summary>
    public int Skip
    {
        get
        {
            var skip = (long)Math.Max(0, PageNumber - 1) * Math.Max(0, PageSize);
            return skip > int.MaxValue ? int.MaxValue : (int)skip;
        }
    }
}

/// <summary>
///     Paginated result container.
/// </summary>
public record PagedResult<T>
{
    public IReadOnlyList<T> Items { get; init; } = [];
    public int TotalCount { get; init; }
    public int PageNumber { get; init; }
    public int PageSize { get; init; }
    public int TotalPages => (int)Math.Ceiling(TotalCount / (double)PageSize);
    public bool HasPreviousPage => PageNumber > 1;
    public bool HasNextPage => PageNumber < TotalPages;

    public static PagedResult<T> Create(IReadOnlyList<T> items, int totalCount, int pageNumber, int pageSize)
    {
        return new PagedResult<T>
        {
            Items = items,
            TotalCount = totalCount,
            PageNumber = pageNumber,
            PageSize = pageSize
        };
    }

    /// <summary>
    ///     Maps the items in the paged result to a new type.
    /// </summary>
    public PagedResult<TOut> Map<TOut>(Func<T, TOut> mapper)
    {
        return new PagedResult<TOut>
        {
            Items = Items.Select(mapper).ToList(),
            TotalCount = TotalCount,
            PageNumber = PageNumber,
            PageSize = PageSize
        };
    }
}
