using Microsoft.EntityFrameworkCore;

namespace Crawl.Infrastructure.Db;

public static class Schema
{
    // Arbitrary key; it only has to be the same for every process that applies the schema.
    private const long LockKey = 7_316_001;

    public static string Script { get; } = ReadScript();

    public static async Task ApplyAsync(CrawlDbContext db, CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // "IF NOT EXISTS" alone can still collide when two processes start at the same moment.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockKey})", cancellationToken);
        await db.Database.ExecuteSqlRawAsync(Script, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static string ReadScript()
    {
        using var stream = typeof(Schema).Assembly.GetManifestResourceStream("Schema.sql")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
