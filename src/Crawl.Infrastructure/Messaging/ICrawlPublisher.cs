using System.Text.Json;

namespace Crawl.Infrastructure.Messaging;

/// <summary>Asks a worker to crawl one page.</summary>
public record CrawlPageMessage(
    Guid MessageId, Guid JobId, long PageId, string Url, int Depth, string CorrelationId);

public interface ICrawlPublisher
{
    /// <summary>Completes only when the broker has the message; throws otherwise.</summary>
    Task PublishAsync(CrawlPageMessage message, CancellationToken cancellationToken = default);
}

/// <summary>Where a message goes when it could not be processed.</summary>
public interface IFailureQueue
{
    /// <summary>Delivers the same body again after a delay, as delivery number <paramref name="attempt"/>.</summary>
    Task RetryAsync(ReadOnlyMemory<byte> body, int attempt, CancellationToken cancellationToken = default);

    Task DeadLetterAsync(
        ReadOnlyMemory<byte> body, int attempt, string reason, CancellationToken cancellationToken = default);
}

/// <summary>Wire format of the queue messages: JSON with camelCase names.</summary>
public static class MessageJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}
