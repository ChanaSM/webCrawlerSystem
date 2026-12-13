namespace Crawl.Worker;

/// <summary>Placeholder for the queue consumer.</summary>
public sealed class CrawlWorker(ILogger<CrawlWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Crawl worker started; no queue consumer yet");
        return Task.CompletedTask;
    }
}
