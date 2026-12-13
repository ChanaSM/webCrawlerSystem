using Crawl.Api.Contracts;
using Crawl.Domain;
using Crawl.Infrastructure.Db;
using Crawl.Infrastructure.Messaging;

namespace Crawl.Api.Endpoints;

public static class JobEndpoints
{
    private const int DefaultMaxDepth = 2;
    private const int HighestMaxDepth = 5;
    private const int DefaultMaxPagesPerJob = 200;
    private const int DefaultPageSize = 20;
    private const int HighestPageSize = 100;

    public static void MapJobEndpoints(this IEndpointRouteBuilder app)
    {
        var jobs = app.MapGroup("/api/jobs");
        jobs.MapPost("", CreateAsync);
        jobs.MapGet("", GetHistoryAsync);
        jobs.MapGet("{jobId:guid}", GetJobAsync);
        jobs.MapGet("{jobId:guid}/tree", GetTreeAsync);
    }

    private static async Task<IResult> CreateAsync(
        CreateJobRequest request, IJobStore store, ICrawlPublisher publisher, IConfiguration configuration,
        ILoggerFactory loggers, HttpContext context)
    {
        var url = request.Url is null ? null : UrlNormalizer.Normalize(request.Url);
        if (url is null)
        {
            return Invalid("url", $"An absolute http or https URL of at most {UrlNormalizer.MaxUrlLength} characters is required.");
        }

        var maxDepth = request.MaxDepth ?? DefaultMaxDepth;
        if (maxDepth is < 0 or > HighestMaxDepth)
        {
            return Invalid("maxDepth", $"Must be between 0 and {HighestMaxDepth}.");
        }

        var maxPages = configuration.GetValue("Crawl:MaxPagesPerJob", DefaultMaxPagesPerJob);

        // Not tied to the request: a client that disconnects must not leave a job that was never published.
        var (jobId, rootPageId) = await store.CreateJobWithRootAsync(
            url, new Uri(url).IdnHost, maxDepth, maxPages, CancellationToken.None);
        var correlationId = context.TraceIdentifier;
        var logger = loggers.CreateLogger(typeof(JobEndpoints));
        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            ["jobId"] = jobId,
            ["correlationId"] = correlationId,
        });

        try
        {
            await publisher.PublishAsync(
                new CrawlPageMessage(Guid.NewGuid(), jobId, rootPageId, url, 0, correlationId),
                CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Publishing the root page of job {jobId} failed", jobId);
            await store.FailJobAsync(jobId, "Message broker unavailable", CancellationToken.None);
            return Results.Problem(
                title: "Message broker unavailable",
                statusCode: StatusCodes.Status503ServiceUnavailable,
                extensions: new Dictionary<string, object?> { ["jobId"] = jobId });
        }

        logger.LogInformation("Created job {jobId} for {url} with depth {maxDepth}", jobId, url, maxDepth);
        return Results.Accepted($"/api/jobs/{jobId}", new CreateJobResponse(jobId));
    }

    private static async Task<IResult> GetJobAsync(Guid jobId, IJobStore store, CancellationToken cancellationToken)
    {
        var summary = await store.GetJobAsync(jobId, cancellationToken);
        return summary is null ? Results.NotFound() : Results.Ok(JobResponse.From(summary));
    }

    private static async Task<IResult> GetTreeAsync(Guid jobId, IJobStore store, CancellationToken cancellationToken)
    {
        var data = await store.GetTreeDataAsync(jobId, cancellationToken);
        return data is null
            ? Results.NotFound()
            : Results.Ok(new TreeResponse(TreeBuilder.Build(data.Pages, data.Edges)));
    }

    private static async Task<IResult> GetHistoryAsync(
        int? page, int? pageSize, IJobStore store, CancellationToken cancellationToken)
    {
        var number = page ?? 1;
        // The upper bound keeps the row offset within an int.
        if (number < 1 || number > int.MaxValue / HighestPageSize)
        {
            return Invalid("page", $"Must be between 1 and {int.MaxValue / HighestPageSize}.");
        }

        var size = Math.Min(pageSize ?? DefaultPageSize, HighestPageSize);
        if (size < 1)
        {
            return Invalid("pageSize", "Must be at least 1.");
        }

        var history = await store.GetHistoryAsync(number, size, cancellationToken);
        return Results.Ok(new HistoryResponse(
            history.Items.Select(HistoryItem.From).ToList(), number, size, history.Total));
    }

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
