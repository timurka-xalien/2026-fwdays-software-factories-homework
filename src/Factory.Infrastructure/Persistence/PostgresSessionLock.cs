using Microsoft.EntityFrameworkCore;

namespace Factory.Infrastructure.Persistence;

// Keep the same session across commits without holding a transaction while external work runs.
public sealed class PostgresSessionLock : IAsyncDisposable
{
    private readonly DbContext db;
    private readonly string key;
    private bool released;

    private PostgresSessionLock(DbContext db, string key) => (this.db, this.key) = (db, key);

    public static async Task<PostgresSessionLock?> TryAcquireAsync(DbContext db, string key, CancellationToken token)
    {
        await db.Database.OpenConnectionAsync(token);
        var acquired = false;
        try
        {
            acquired = await db.Database.SqlQuery<bool>(
                $"""SELECT pg_try_advisory_lock(hashtextextended({key}, 0)) AS "Value" """).SingleAsync(token);
            return acquired ? new PostgresSessionLock(db, key) : null;
        }
        finally
        {
            if (!acquired)
                await db.Database.CloseConnectionAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (released)
            return;
        released = true;
        try
        {
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_unlock(hashtextextended({key}, 0))", CancellationToken.None);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}
