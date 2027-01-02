namespace BlazorBlogs.Data;

/// <summary>One page of a list. <see cref="Page"/> starts at 1.</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);
