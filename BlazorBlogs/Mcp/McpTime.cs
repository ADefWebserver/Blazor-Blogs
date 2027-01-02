namespace BlazorBlogs.Mcp;

/// <summary>SQL Server returns dates without a time zone. These columns are UTC.</summary>
public static class McpTime
{
    public static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    public static DateTime? Utc(DateTime? value) => value is DateTime date ? Utc(date) : null;
}
