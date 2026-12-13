using Crawl.Domain;
using Crawl.Infrastructure.Db;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Crawl.Tests;

/// <summary>Needs PostgreSQL: set CRAWL_TEST_DB to a connection string, otherwise skipped.</summary>
public sealed class DbFactAttribute : FactAttribute
{
    public const string Variable = "CRAWL_TEST_DB";

    public DbFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable)))
        {
            Skip = $"{Variable} is not set";
        }
    }
}

[Trait("Category", "Db")]
public class PageStoreDbTests
{
    private const string Root = "https://site.test/";

    [DbFact]
    public async Task Saving_the_same_result_twice_creates_no_duplicate_rows()
    {
        await using var db = await OpenAsync();
        var store = new PageStore(db);
        var (jobId, rootId) = await store.CreateJobWithRootAsync(Root, "site.test", 2, 200);

        var first = await store.SavePageResultAsync(jobId, rootId, 0, Done(Child(1), Child(2)));
        var second = await store.SavePageResultAsync(jobId, rootId, 0, Done(Child(1), Child(2)));

        Assert.Equal([Child(1), Child(2)], first.Select(p => p.Url));
        Assert.Empty(second);
        Assert.Equal(3, await db.Pages.CountAsync(p => p.JobId == jobId));
        Assert.Equal(2, await db.Edges.CountAsync(e => e.JobId == jobId));
        Assert.Equal(2, (await store.GetQueuedChildrenAsync(jobId, rootId)).Count);
    }

    [DbFact]
    public async Task Page_limit_counts_the_root()
    {
        await using var db = await OpenAsync();
        var store = new PageStore(db);
        var (jobId, rootId) = await store.CreateJobWithRootAsync(Root, "site.test", 2, 5);

        var added = await store.SavePageResultAsync(
            jobId, rootId, 0, Done(Enumerable.Range(1, 10).Select(Child).ToArray()));

        Assert.Equal(4, added.Count);
        Assert.Equal(5, (await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId)).PageCount);
        Assert.Equal(5, await db.Pages.CountAsync(p => p.JobId == jobId));
    }

    [DbFact]
    public async Task Job_completes_once_and_only_after_the_last_page()
    {
        await using var db = await OpenAsync();
        var store = new PageStore(db);
        var (jobId, rootId) = await store.CreateJobWithRootAsync(Root, "site.test", 2, 200);
        await store.MarkRunningAsync(jobId);
        var child = Assert.Single(await store.SavePageResultAsync(jobId, rootId, 0, Done(Child(1))));

        Assert.False(await store.TryCompleteJobAsync(jobId));
        await store.MarkPageFailedAsync(jobId, child.Id, "boom");
        Assert.True(await store.TryCompleteJobAsync(jobId));
        Assert.False(await store.TryCompleteJobAsync(jobId));

        var summary = await store.GetJobAsync(jobId);
        Assert.Equal(JobStatus.Completed, summary!.Job.Status);
        Assert.Equal((0, 1, 1), (summary.PagesQueued, summary.PagesDone, summary.PagesFailed));
        Assert.NotNull(summary.Job.CompletedAt);
    }

    [DbFact]
    public async Task Failed_root_fails_the_job_with_its_error()
    {
        await using var db = await OpenAsync();
        var store = new PageStore(db);
        var (jobId, rootId) = await store.CreateJobWithRootAsync(Root, "site.test", 2, 200);

        await store.MarkPageFailedAsync(jobId, rootId, "HTTP 404");
        await store.TryCompleteJobAsync(jobId);

        var job = (await store.GetJobAsync(jobId))!.Job;
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Equal("HTTP 404", job.FailureReason);

        await store.FailJobAsync(jobId, "too late");
        Assert.Equal("HTTP 404", (await store.GetJobAsync(jobId))!.Job.FailureReason);
    }

    [DbFact]
    public async Task Shorter_path_found_later_lowers_the_depth_and_queues_the_page_again()
    {
        await using var db = await OpenAsync();
        var store = new PageStore(db);
        var (jobId, rootId) = await store.CreateJobWithRootAsync(Root, "site.test", 2, 200);
        var top = await store.SavePageResultAsync(jobId, rootId, 0, Done(Child(1), Child(2)));
        var deep = Assert.Single(await store.SavePageResultAsync(jobId, top[0].Id, 1, Done(Child(3))));
        // Child 3 is processed at the depth limit, so its links are not followed yet.
        await store.SavePageResultAsync(jobId, deep.Id, 2, Done(Child(4)) with { ChildrenToEnqueue = [] });
        // Stand-in for a page one step closer to the root: move child 2 up to depth 0.
        await db.Pages.Where(p => p.Id == top[1].Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Depth, 0));

        var again = await store.SavePageResultAsync(jobId, top[1].Id, 0, Done(Child(3)));

        Assert.Equal((deep.Id, 1), (Assert.Single(again).Id, again[0].Depth));
    }

    [DbFact]
    public async Task Page_found_closer_while_processed_at_the_limit_stays_queued()
    {
        await using var db = await OpenAsync();
        var store = new PageStore(db);
        var (jobId, rootId) = await store.CreateJobWithRootAsync(Root, "site.test", 2, 200);

        var again = await store.SavePageResultAsync(jobId, rootId, processedDepth: 2, Done(Child(1)));

        Assert.Equal(rootId, Assert.Single(again).Id);
        Assert.Equal(PageStatus.Queued, (await store.GetPageAsync(rootId))!.Status);
    }

    [DbFact]
    public async Task Tree_and_history_read_back_what_was_saved()
    {
        await using var db = await OpenAsync();
        var store = new PageStore(db);
        var (jobId, rootId) = await store.CreateJobWithRootAsync(Root, "site.test", 2, 200);
        await store.SavePageResultAsync(jobId, rootId, 0, Done(Child(1)));

        var data = await store.GetTreeDataAsync(jobId);
        var tree = TreeBuilder.Build(data!.Pages, data.Edges);
        var history = await store.GetHistoryAsync(1, 100);

        Assert.Equal(Child(1), Assert.Single(tree.Children).Url);
        Assert.Equal(1, tree.OutgoingLinkCount);
        Assert.Contains(history.Items, j => j.Id == jobId);
        Assert.Null(await store.GetTreeDataAsync(Guid.NewGuid()));
    }

    private static string Child(int n) => $"{Root}{n}";

    private static PageResult Done(params string[] links) =>
        new(PageStatus.Done, 200, null, links, new LinkRatio(links.Length, links.Length, 1), links);

    private static async Task<CrawlDbContext> OpenAsync()
    {
        var connectionString = Environment.GetEnvironmentVariable(DbFactAttribute.Variable);
        var db = new CrawlDbContext(
            new DbContextOptionsBuilder<CrawlDbContext>().UseNpgsql(connectionString).Options);
        await Schema.ApplyAsync(db);
        return db;
    }
}
