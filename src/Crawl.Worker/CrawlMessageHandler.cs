using System.Text.Json;
using Crawl.Domain;
using Crawl.Infrastructure.Db;
using Crawl.Infrastructure.Messaging;

namespace Crawl.Worker;

/// <summary>
/// Processes one delivery. Returning means the message may be acknowledged; throwing means it must stay.
/// </summary>
public class CrawlMessageHandler(
    IWorkStore store, PageProcessor processor, ICrawlPublisher publisher, IFailureQueue failures,
    ILogger<CrawlMessageHandler> logger)
{
    /// <param name="attempt">Number of this delivery, starting at 1.</param>
    public async Task HandleAsync(ReadOnlyMemory<byte> body, int attempt, CancellationToken cancellationToken)
    {
        var message = Parse(body);
        if (message is null)
        {
            logger.LogError("Unreadable message sent to the dead-letter queue");
            await failures.DeadLetterAsync(body, attempt, "Unreadable message", cancellationToken);
            return;
        }

        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            ["jobId"] = message.JobId,
            ["correlationId"] = message.CorrelationId,
            ["pageId"] = message.PageId,
            ["attempt"] = attempt,
        });

        try
        {
            var page = await store.GetPageAsync(message.PageId, cancellationToken);
            if (page is null || page.JobId != message.JobId)
            {
                logger.LogError("Message for an unknown page sent to the dead-letter queue");
                await failures.DeadLetterAsync(body, attempt, "Unknown page", cancellationToken);
                return;
            }

            await ProcessAsync(message, page, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            if (RetryPolicy.ShouldRetryMessage(attempt))
            {
                logger.LogWarning(exception, "Processing failed; the message will be delivered again");
                await failures.RetryAsync(body, attempt + 1, cancellationToken);
                return;
            }

            logger.LogError(exception, "Processing failed for good; the message goes to the dead-letter queue");
            // Dead-letter first: if the database is down the lines below throw, and nothing is lost.
            await failures.DeadLetterAsync(body, attempt, exception.Message, cancellationToken);
            await store.MarkPageFailedAsync(message.JobId, message.PageId, exception.Message, cancellationToken);
            await TryCompleteAsync(message.JobId, cancellationToken);
        }
    }

    private async Task ProcessAsync(CrawlPageMessage message, PageWork page, CancellationToken cancellationToken)
    {
        IReadOnlyList<PageRef> toPublish;
        if (page.Status == PageStatus.Queued)
        {
            await store.MarkRunningAsync(page.JobId, cancellationToken);
            var result = await processor.ProcessAsync(
                new Uri(page.Url), page.Depth, page.MaxDepth, page.StartHost, cancellationToken);
            toPublish = await store.SavePageResultAsync(
                page.JobId, message.PageId, page.Depth, result, cancellationToken);
            logger.LogInformation(
                "Processed {url}: {status}, {links} links", page.Url, result.Status, result.Links.Count);
        }
        else
        {
            // Delivered twice: the publish after the first commit may never have happened.
            toPublish = await store.GetQueuedChildrenAsync(page.JobId, message.PageId, cancellationToken);
        }

        foreach (var next in toPublish)
        {
            await publisher.PublishAsync(
                new CrawlPageMessage(
                    Guid.NewGuid(), page.JobId, next.Id, next.Url, next.Depth, message.CorrelationId),
                cancellationToken);
        }

        await TryCompleteAsync(page.JobId, cancellationToken);
    }

    private async Task TryCompleteAsync(Guid jobId, CancellationToken cancellationToken)
    {
        if (await store.TryCompleteJobAsync(jobId, cancellationToken))
        {
            logger.LogInformation("Job {jobId} finished", jobId);
        }
    }

    private static CrawlPageMessage? Parse(ReadOnlyMemory<byte> body)
    {
        try
        {
            var message = JsonSerializer.Deserialize<CrawlPageMessage>(body.Span, MessageJson.Options);
            return message is { PageId: > 0, CorrelationId: not null } && message.JobId != Guid.Empty
                ? message
                : null;
        }
        catch (JsonException)
        {
            return null; // the caller dead-letters it
        }
    }
}
