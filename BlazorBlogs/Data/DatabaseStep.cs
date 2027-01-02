using System.Data;
using BlazorBlogs.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace BlazorBlogs.Data;

public static class DatabaseStep
{
    /// <summary>
    /// Reads, checks and saves in one step. The database keeps what the action has read
    /// unchanged until it has saved, also for the pages of the website. So a check of the old
    /// values is still true when the new ones are saved.
    /// </summary>
    /// <param name="action">
    /// Reads and saves with this context. It can run again after a database error that may
    /// pass, so anything that cannot be undone, such as deleting a file, comes after this call.
    /// </param>
    public static Task<T> RunInOneStepAsync<T>(
        this BlazorBlogsContext context,
        Func<Task<T>> action,
        CancellationToken ct) =>
        context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            try
            {
                await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                var result = await action();
                await transaction.CommitAsync(CancellationToken.None);
                return result;
            }
            catch
            {
                // Otherwise the next save of this context would save what has failed here
                context.ChangeTracker.Clear();
                throw;
            }
        });
}
