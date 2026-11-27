using Microsoft.EntityFrameworkCore;

namespace FeatureFlags.Api.Endpoints;

public record Paged<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);

/// <summary>?page= (from 1) and ?pageSize= (1 to 100, default 50).</summary>
public record PageQuery(int? Page, int? PageSize)
{
    public const int DefaultSize = 50;
    public const int MaxSize = 100;
    private const int MaxPage = 1_000_000;

    /// <summary>The query must already have a stable, unique ordering, or pages can overlap.</summary>
    public async Task<IResult> ApplyAsync<TEntity, TResponse>(IQueryable<TEntity> ordered, Func<TEntity, TResponse> map)
    {
        var (page, size) = (Page ?? 1, PageSize ?? DefaultSize);
        var errors = new Dictionary<string, string[]>();
        if (page is < 1 or > MaxPage) errors["page"] = [$"page must be between 1 and {MaxPage}."];
        if (size is < 1 or > MaxSize) errors["pageSize"] = [$"pageSize must be between 1 and {MaxSize}."];
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        var total = await ordered.CountAsync();
        var items = await ordered.Skip((page - 1) * size).Take(size).ToListAsync();
        return Results.Ok(new Paged<TResponse>(items.Select(map).ToList(), page, size, total));
    }
}
