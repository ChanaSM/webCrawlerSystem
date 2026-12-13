using Crawl.Infrastructure.Db;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Crawl.Tests;

/// <summary>Checks that need no database server.</summary>
public class SchemaTests
{
    private static CrawlDbContext Context() => new(
        new DbContextOptionsBuilder<CrawlDbContext>().UseNpgsql("Host=unused").Options);

    [Fact]
    public void Every_mapped_column_is_defined_in_the_schema_script()
    {
        using var db = Context();

        foreach (var entity in db.Model.GetEntityTypes())
        {
            var table = StoreObjectIdentifier.Table(entity.GetTableName()!);
            var start = Schema.Script.IndexOf($"CREATE TABLE IF NOT EXISTS {table.Name} (", StringComparison.Ordinal);
            Assert.True(start >= 0, $"table {table.Name} is missing");
            var definition = Schema.Script[start..Schema.Script.IndexOf(");", start, StringComparison.Ordinal)];

            foreach (var property in entity.GetProperties())
            {
                Assert.Matches($@"\n\s+{property.GetColumnName(table)}\s", definition);
            }
        }
    }

    [Theory]
    [InlineData("UNIQUE (job_id, url)")]
    [InlineData("PRIMARY KEY (job_id, parent_page_id, child_page_id)")]
    [InlineData("ON pages (job_id, status)")]
    [InlineData("ON edges (job_id, child_page_id)")]
    [InlineData("ON jobs (created_at DESC, id DESC)")]
    public void Schema_has_the_keys_and_indexes(string clause) => Assert.Contains(clause, Schema.Script);

    [Fact]
    public void History_is_ordered_newest_first_and_paged_in_sql()
    {
        using var db = Context();

        var sql = new PageStore(db).HistoryQuery(page: 3, pageSize: 20).ToQueryString();

        Assert.Contains("ORDER BY j.created_at DESC, j.id DESC", sql);
        Assert.Contains("LIMIT", sql);
        Assert.Contains("OFFSET", sql);
    }
}
