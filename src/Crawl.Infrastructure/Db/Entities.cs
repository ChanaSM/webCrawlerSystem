using Crawl.Domain;

namespace Crawl.Infrastructure.Db;

public class JobEntity
{
    public Guid Id { get; set; }
    public required string Url { get; set; }
    public required string StartHost { get; set; }
    public int MaxDepth { get; set; }
    public int MaxPages { get; set; }
    public JobStatus Status { get; set; }

    /// <summary>Number of page rows of the job; only changed while the job row is locked.</summary>
    public int PageCount { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? FailureReason { get; set; }
}

// The outgoing_links, http_status, internal_links, error and processed_at columns are
// written by PageStore's SQL only and are not read by any query, so they are not mapped.
public class PageEntity
{
    public long Id { get; set; }
    public Guid JobId { get; set; }
    public required string Url { get; set; }
    public int Depth { get; set; }
    public PageStatus Status { get; set; }
    public int TotalLinks { get; set; }
    public double Ratio { get; set; }
}

public class EdgeEntity
{
    public Guid JobId { get; set; }
    public long ParentPageId { get; set; }
    public long ChildPageId { get; set; }
}
