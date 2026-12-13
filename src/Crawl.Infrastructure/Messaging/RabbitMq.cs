using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using RabbitMQ.Client;

namespace Crawl.Infrastructure.Messaging;

/// <summary>
/// One shared broker connection, opened on first use and reopened after it is lost,
/// so that a process can start before the broker does.
/// </summary>
/// <param name="url">For example amqp://user:password@host:5672/; null when not configured.</param>
public sealed class RabbitConnection(string? url) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;

    public async Task<IConnection> GetAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_connection is { IsOpen: true })
            {
                return _connection;
            }

            if (string.IsNullOrEmpty(url))
            {
                throw new InvalidOperationException("ConnectionStrings:RabbitMq is not set.");
            }

            if (_connection is not null)
            {
                await _connection.DisposeAsync();
                _connection = null;
            }

            var factory = new ConnectionFactory
            {
                Uri = new Uri(url),
                // Reconnecting is done here and in the consumer loop, in one visible way.
                AutomaticRecoveryEnabled = false,
                RequestedConnectionTimeout = TimeSpan.FromSeconds(5),
            };
            return _connection = await factory.CreateConnectionAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
    }
}

/// <summary>The queues. Declaring them again is harmless, so publisher and consumer both do it.</summary>
public static class RabbitTopology
{
    public const string PagesQueue = "crawl.pages";
    public const string RetryQueue = "crawl.pages.retry";
    public const string DeadLetterQueue = "crawl.pages.dlq";
    public const int RetryDelayMilliseconds = 5000;

    public static async Task DeclareAsync(IChannel channel, CancellationToken cancellationToken = default)
    {
        await DeclareDurableAsync(channel, PagesQueue, null, cancellationToken);
        await DeclareDurableAsync(channel, DeadLetterQueue, null, cancellationToken);
        // Nobody consumes the retry queue: a message expires there and the broker moves it back.
        await DeclareDurableAsync(
            channel,
            RetryQueue,
            new Dictionary<string, object?>
            {
                ["x-message-ttl"] = RetryDelayMilliseconds,
                ["x-dead-letter-exchange"] = "",
                ["x-dead-letter-routing-key"] = PagesQueue,
            },
            cancellationToken);
    }

    private static Task DeclareDurableAsync(
        IChannel channel, string queue, IDictionary<string, object?>? arguments,
        CancellationToken cancellationToken) =>
        channel.QueueDeclareAsync(
            queue, durable: true, exclusive: false, autoDelete: false, arguments,
            cancellationToken: cancellationToken);
}

/// <summary>Publishes persistent messages and waits until the broker confirms each one.</summary>
public sealed class RabbitPublisher(RabbitConnection connection) : ICrawlPublisher, IFailureQueue, IAsyncDisposable
{
    public const string AttemptHeader = "x-attempt";
    public const string ErrorHeader = "x-error";
    private static readonly TimeSpan PublishTimeout = TimeSpan.FromSeconds(10);

    // A channel must not be used by two publishes at once.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IChannel? _channel;

    public Task PublishAsync(CrawlPageMessage message, CancellationToken cancellationToken = default) =>
        SendAsync(
            RabbitTopology.PagesQueue,
            JsonSerializer.SerializeToUtf8Bytes(message, MessageJson.Options),
            new Dictionary<string, object?> { [AttemptHeader] = 1 },
            cancellationToken);

    public Task RetryAsync(ReadOnlyMemory<byte> body, int attempt, CancellationToken cancellationToken = default) =>
        SendAsync(
            RabbitTopology.RetryQueue,
            body,
            new Dictionary<string, object?> { [AttemptHeader] = attempt },
            cancellationToken);

    public Task DeadLetterAsync(
        ReadOnlyMemory<byte> body, int attempt, string reason, CancellationToken cancellationToken = default) =>
        SendAsync(
            RabbitTopology.DeadLetterQueue,
            body,
            new Dictionary<string, object?> { [AttemptHeader] = attempt, [ErrorHeader] = reason },
            cancellationToken);

    private async Task SendAsync(
        string queue, ReadOnlyMemory<byte> body, Dictionary<string, object?> headers,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(PublishTimeout);

        await _gate.WaitAsync(timeout.Token);
        try
        {
            var channel = await GetChannelAsync(timeout.Token);
            var properties = new BasicProperties
            {
                Persistent = true,
                ContentType = "application/json",
                Headers = headers,
            };
            // With confirmation tracking this throws if the broker refuses or cannot route the message.
            await channel.BasicPublishAsync("", queue, mandatory: true, properties, body, timeout.Token);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IChannel> GetChannelAsync(CancellationToken cancellationToken)
    {
        if (_channel is { IsOpen: true })
        {
            return _channel;
        }

        if (_channel is not null)
        {
            await _channel.DisposeAsync();
            _channel = null;
        }

        var broker = await connection.GetAsync(cancellationToken);
        var channel = await broker.CreateChannelAsync(
            new CreateChannelOptions(
                publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            cancellationToken);
        await RabbitTopology.DeclareAsync(channel, cancellationToken);
        return _channel = channel;
    }

    public async ValueTask DisposeAsync()
    {
        if (_channel is not null)
        {
            await _channel.DisposeAsync();
        }
    }
}

public class RabbitHealthCheck(RabbitConnection connection) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var broker = await connection.GetAsync(cancellationToken);
            return broker.IsOpen
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("The broker connection is closed");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("Cannot connect to the broker", exception);
        }
    }
}
