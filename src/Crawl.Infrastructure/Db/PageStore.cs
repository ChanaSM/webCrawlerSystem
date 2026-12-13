using System.Data;
using System.Text.Json;
using Crawl.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Crawl.Infrastructure.Db;

/// <summary>A page that needs a crawl message.</summary>
public record PageRef(long Id, string Url, int Depth);

public record PageWork(Guid JobId, PageStatus Status, string Url, int Depth, string StartHost, int MaxDepth);

public record JobSummary(JobEntity Job, int PagesQueued, int PagesDone, int PagesFailed);

public record TreeData(IReadOnlyList<TreePage> Pages, IReadOnlyList<TreeEdge> Edges);

public record HistoryPage(IReadOnlyList<JobEntity> Items, int Total);

/// <summary>All reads and writes of crawl data. Every write is safe to repeat.</summary>
public class PageStore(CrawlDbContext db) : IJobStore, IWorkStore
{
    public async Task<(Guid JobId, long RootPageId)> CreateJobWithRootAsync(
        string url, string startHost, int maxDepth, int maxPages, CancellationToken cancellationToken = default)
    {
        var job = new JobEntity
        {
            Id = Guid.NewGuid(),
            Url = url,
            StartHost = startHost,
            MaxDepth = maxDepth,
            MaxPages = maxPages,
            Status = JobStatus.Pending,
            PageCount = 1,
        };
        var root = new PageEntity { JobId = job.Id, Url = url, Depth = 0, Status = PageStatus.Queued };

        db.Add(job);
        db.Add(root);
        await db.SaveChangesAsync(cancellationToken); // one transaction for both rows

        return (job.Id, root.Id);
    }

    public async Task<PageWork?> GetPageAsync(long pageId, CancellationToken cancellationToken = default) =>
        await (
            from page in db.Pages
            join job in db.Jobs on page.JobId equals job.Id
            where page.Id == pageId
            select new PageWork(job.Id, page.Status, page.Url, page.Depth, job.StartHost, job.MaxDepth))
            .SingleOrDefaultAsync(cancellationToken);

    public Task MarkRunningAsync(Guid jobId, CancellationToken cancellationToken = default) =>
        db.Database.ExecuteSqlAsync(
            $"UPDATE jobs SET status = 'Running', started_at = now() WHERE id = {jobId} AND status = 'Pending'",
            cancellationToken);

    /// <summary>
    /// Stores the outcome of a queued page, its new children and edges, in one transaction.
    /// </summary>
    /// <param name="processedDepth">The page depth that <paramref name="result"/> was computed with.</param>
    /// <returns>The pages to publish a message for, once this has committed.</returns>
    public async Task<IReadOnlyList<PageRef>> SavePageResultAsync(
        Guid jobId, long pageId, int processedDepth, PageResult result,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // The job row lock makes writers of one job take turns, so the page limit cannot be overshot.
        var job = (await db.Jobs
            .FromSql($"SELECT * FROM jobs WHERE id = {jobId} FOR UPDATE")
            .AsNoTracking()
            .ToListAsync(cancellationToken)).Single();
        var page = await db.Pages.AsNoTracking()
            .SingleAsync(p => p.Id == pageId && p.JobId == jobId, cancellationToken);

        if (page.Status != PageStatus.Queued)
        {
            return []; // delivered twice
        }

        if (page.Depth < job.MaxDepth && processedDepth >= job.MaxDepth)
        {
            // A shorter path was found during the fetch, so the links skipped at the limit are now wanted.
            return [new PageRef(page.Id, page.Url, page.Depth)];
        }

        await SavePageAsync(pageId, result, cancellationToken);

        var toPublish = new List<PageRef>();
        if (result.ChildrenToEnqueue.Count > 0)
        {
            var urls = result.ChildrenToEnqueue.ToArray();
            toPublish.AddRange(await LowerDepthsAsync(job, urls, page.Depth + 1, cancellationToken));

            var added = await InsertChildrenAsync(job, urls, page.Depth + 1, cancellationToken);
            toPublish.AddRange(added);

            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO edges (job_id, parent_page_id, child_page_id)
                SELECT {jobId}, {pageId}, id FROM pages WHERE job_id = {jobId} AND url = ANY({TextArray(urls)})
                ON CONFLICT DO NOTHING
                """,
                cancellationToken);
            await db.Database.ExecuteSqlAsync(
                $"UPDATE jobs SET page_count = page_count + {added.Count} WHERE id = {jobId}",
                cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return toPublish;
    }

    /// <summary>For a redelivered parent: the publish after its commit may never have happened.</summary>
    public async Task<IReadOnlyList<PageRef>> GetQueuedChildrenAsync(
        Guid jobId, long pageId, CancellationToken cancellationToken = default) =>
        await (
            from edge in db.Edges
            join child in db.Pages on edge.ChildPageId equals child.Id
            where edge.JobId == jobId && edge.ParentPageId == pageId && child.Status == PageStatus.Queued
            orderby child.Id
            select new PageRef(child.Id, child.Url, child.Depth))
            .ToListAsync(cancellationToken);

    public Task MarkPageFailedAsync(
        Guid jobId, long pageId, string error, CancellationToken cancellationToken = default) =>
        db.Database.ExecuteSqlAsync(
            $"""
            UPDATE pages SET status = 'Failed', error = {error}, processed_at = now()
            WHERE id = {pageId} AND job_id = {jobId} AND status = 'Queued'
            """,
            cancellationToken);

    /// <summary>Ends the job if no page is queued. True only for the call that made the change.</summary>
    public async Task<bool> TryCompleteJobAsync(Guid jobId, CancellationToken cancellationToken = default) =>
        await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE jobs SET
                status = CASE WHEN EXISTS (
                    SELECT 1 FROM pages WHERE job_id = {jobId} AND depth = 0 AND status = 'Failed')
                    THEN 'Failed' ELSE 'Completed' END,
                failure_reason = (
                    SELECT error FROM pages WHERE job_id = {jobId} AND depth = 0 AND status = 'Failed'),
                completed_at = now()
            WHERE id = {jobId} AND status IN ('Pending', 'Running')
                AND NOT EXISTS (SELECT 1 FROM pages WHERE job_id = {jobId} AND status = 'Queued')
            """,
            cancellationToken) == 1;

    /// <summary>Ends a job that cannot be processed at all, for example when publishing its root failed.</summary>
    public Task FailJobAsync(Guid jobId, string reason, CancellationToken cancellationToken = default) =>
        db.Database.ExecuteSqlAsync(
            $"""
            UPDATE jobs SET status = 'Failed', failure_reason = {reason}, completed_at = now()
            WHERE id = {jobId} AND status IN ('Pending', 'Running')
            """,
            cancellationToken);

    public async Task<JobSummary?> GetJobAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        var job = await db.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == jobId, cancellationToken);
        if (job is null)
        {
            return null;
        }

        var counts = await db.Pages
            .Where(p => p.JobId == jobId)
            .GroupBy(p => p.Status)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.Key, row => row.Count, cancellationToken);

        return new JobSummary(
            job,
            counts.GetValueOrDefault(PageStatus.Queued),
            counts.GetValueOrDefault(PageStatus.Done),
            counts.GetValueOrDefault(PageStatus.Failed));
    }

    public async Task<TreeData?> GetTreeDataAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        // One snapshot for both queries, so that no edge points at a page that was not loaded.
        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);

        var pages = await db.Pages
            .Where(p => p.JobId == jobId)
            .Select(p => new TreePage(p.Id, p.Url, p.Depth, p.Status, p.Ratio, p.TotalLinks))
            .ToListAsync(cancellationToken);
        if (pages.Count == 0)
        {
            return null; // every job has at least its root page
        }

        var edges = await db.Edges
            .Where(e => e.JobId == jobId)
            .Select(e => new TreeEdge(e.ParentPageId, e.ChildPageId))
            .ToListAsync(cancellationToken);

        return new TreeData(pages, edges);
    }

    /// <param name="page">Starts at 1.</param>
    public async Task<HistoryPage> GetHistoryAsync(
        int page, int pageSize, CancellationToken cancellationToken = default) =>
        new(
            await HistoryQuery(page, pageSize).ToListAsync(cancellationToken),
            await db.Jobs.CountAsync(cancellationToken));

    public IQueryable<JobEntity> HistoryQuery(int page, int pageSize) =>
        db.Jobs.AsNoTracking()
            .OrderByDescending(j => j.CreatedAt)
            .ThenByDescending(j => j.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize);

    private Task SavePageAsync(long pageId, PageResult result, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlAsync(
            $"""
            UPDATE pages SET
                status = {result.Status.ToString()},
                http_status = {result.HttpStatus},
                outgoing_links = {JsonSerializer.Serialize(result.Links)}::jsonb,
                internal_links = {result.Ratio.Internal},
                total_links = {result.Ratio.Total},
                ratio = {result.Ratio.Ratio},
                error = {result.Error},
                processed_at = now()
            WHERE id = {pageId}
            """,
            cancellationToken);

    /// <summary>
    /// Workers do not finish strictly level by level, so a known page can turn out to be closer to the root.
    /// If it was already processed, it is queued again so that its own links get the lower depth too.
    /// </summary>
    private async Task<IEnumerable<PageRef>> LowerDepthsAsync(
        JobEntity job, string[] urls, int depth, CancellationToken cancellationToken)
    {
        var lowered = await db.Database
            .SqlQuery<LoweredPage>(
                $"""
                UPDATE pages SET
                    depth = {depth},
                    status = CASE WHEN status = 'Done' AND internal_links > 0 AND {depth} < {job.MaxDepth}
                        THEN 'Queued' ELSE status END
                WHERE job_id = {job.Id} AND url = ANY({TextArray(urls)}) AND depth > {depth}
                RETURNING id AS "Id", url AS "Url", depth AS "Depth", status AS "Status"
                """)
            .ToListAsync(cancellationToken);

        return lowered
            .Where(row => row.Status == nameof(PageStatus.Queued))
            .Select(row => new PageRef(row.Id, row.Url, row.Depth));
    }

    /// <summary>Inserts the unknown URLs, in discovery order, as far as the job's page limit allows.</summary>
    private Task<List<PageRef>> InsertChildrenAsync(
        JobEntity job, string[] urls, int depth, CancellationToken cancellationToken) =>
        db.Database
            .SqlQuery<PageRef>(
                $"""
                INSERT INTO pages (job_id, url, depth, status)
                SELECT {job.Id}, found.url, {depth}, 'Queued'
                FROM unnest({TextArray(urls)}) WITH ORDINALITY AS found(url, ord)
                WHERE NOT EXISTS (SELECT 1 FROM pages p WHERE p.job_id = {job.Id} AND p.url = found.url)
                ORDER BY found.ord
                LIMIT {Math.Max(0, job.MaxPages - job.PageCount)}
                ON CONFLICT (job_id, url) DO NOTHING
                RETURNING id AS "Id", url AS "Url", depth AS "Depth"
                """)
            .ToListAsync(cancellationToken);

    // Typed explicitly, so the whole array reaches PostgreSQL as one text[] parameter.
    private static NpgsqlParameter TextArray(string[] values) =>
        new() { Value = values, NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text };

    private record LoweredPage(long Id, string Url, int Depth, string Status);
}
