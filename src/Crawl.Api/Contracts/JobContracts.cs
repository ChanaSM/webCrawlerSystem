using Crawl.Domain;
using Crawl.Infrastructure.Db;

namespace Crawl.Api.Contracts;

public record CreateJobRequest(string? Url, int? MaxDepth);

public record CreateJobResponse(Guid JobId);

public record JobResponse(
    Guid JobId, string Url, int MaxDepth, int MaxPages, JobStatus Status,
    DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt, string? FailureReason,
    int PagesQueued, int PagesDone, int PagesFailed)
{
    public static JobResponse From(JobSummary summary)
    {
        var job = summary.Job;
        return new JobResponse(
            job.Id, job.Url, job.MaxDepth, job.MaxPages, job.Status,
            job.CreatedAt, job.StartedAt, job.CompletedAt, job.FailureReason,
            summary.PagesQueued, summary.PagesDone, summary.PagesFailed);
    }
}

public record TreeResponse(TreeNode Root);

public record HistoryItem(
    Guid JobId, string Url, int MaxDepth, JobStatus Status,
    DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt, string? FailureReason)
{
    public static HistoryItem From(JobEntity job) =>
        new(job.Id, job.Url, job.MaxDepth, job.Status,
            job.CreatedAt, job.StartedAt, job.CompletedAt, job.FailureReason);
}

public record HistoryResponse(IReadOnlyList<HistoryItem> Items, int Page, int PageSize, int Total);
