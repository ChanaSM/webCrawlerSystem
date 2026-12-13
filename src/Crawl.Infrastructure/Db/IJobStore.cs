using Crawl.Domain;

namespace Crawl.Infrastructure.Db;

/// <summary>What the API needs from storage.</summary>
public interface IJobStore
{
    Task<(Guid JobId, long RootPageId)> CreateJobWithRootAsync(
        string url, string startHost, int maxDepth, int maxPages, CancellationToken cancellationToken = default);

    Task FailJobAsync(Guid jobId, string reason, CancellationToken cancellationToken = default);

    Task<JobSummary?> GetJobAsync(Guid jobId, CancellationToken cancellationToken = default);

    Task<TreeData?> GetTreeDataAsync(Guid jobId, CancellationToken cancellationToken = default);

    Task<HistoryPage> GetHistoryAsync(int page, int pageSize, CancellationToken cancellationToken = default);
}

/// <summary>What the worker needs from storage.</summary>
public interface IWorkStore
{
    Task<PageWork?> GetPageAsync(long pageId, CancellationToken cancellationToken = default);

    Task MarkRunningAsync(Guid jobId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PageRef>> SavePageResultAsync(
        Guid jobId, long pageId, int processedDepth, PageResult result,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PageRef>> GetQueuedChildrenAsync(
        Guid jobId, long pageId, CancellationToken cancellationToken = default);

    Task MarkPageFailedAsync(
        Guid jobId, long pageId, string error, CancellationToken cancellationToken = default);

    Task<bool> TryCompleteJobAsync(Guid jobId, CancellationToken cancellationToken = default);
}
