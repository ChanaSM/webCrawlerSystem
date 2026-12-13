using Crawl.Infrastructure.Db;
using Crawl.Infrastructure.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Crawl.Worker;

/// <summary>
/// Consumes page messages with manual acknowledgement. Waits for the database and the broker,
/// and starts over after the channel is lost.
/// </summary>
public sealed class CrawlWorker(
    RabbitConnection rabbit, IServiceScopeFactory scopes, ILogger<CrawlWorker> logger) : BackgroundService
{
    private const ushort Prefetch = 8;
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield(); // do not hold up host startup, or /health, while connecting

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using (var scope = scopes.CreateAsyncScope())
                {
                    await Schema.ApplyAsync(
                        scope.ServiceProvider.GetRequiredService<CrawlDbContext>(), stoppingToken);
                }

                await ConsumeUntilClosedAsync(stoppingToken);
                logger.LogWarning("The broker channel closed; reconnecting");
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Cannot consume yet; trying again in {pause}", Pause);
            }

            await Task.Delay(Pause, stoppingToken);
        }
    }

    private async Task ConsumeUntilClosedAsync(CancellationToken stoppingToken)
    {
        var connection = await rabbit.GetAsync(stoppingToken);
        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(
                publisherConfirmationsEnabled: false,
                publisherConfirmationTrackingEnabled: false,
                consumerDispatchConcurrency: Prefetch),
            stoppingToken);
        await RabbitTopology.DeclareAsync(channel, stoppingToken);
        await channel.BasicQosAsync(0, Prefetch, global: false, stoppingToken);

        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.ChannelShutdownAsync += (_, _) =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) => DeliverAsync(channel, delivery, stoppingToken);
        await channel.BasicConsumeAsync(RabbitTopology.PagesQueue, autoAck: false, consumer, stoppingToken);
        logger.LogInformation("Consuming {queue}", RabbitTopology.PagesQueue);

        await closed.Task.WaitAsync(stoppingToken);
    }

    private async Task DeliverAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope(); // one DbContext per message
            var handler = scope.ServiceProvider.GetRequiredService<CrawlMessageHandler>();
            await handler.HandleAsync(delivery.Body, Attempt(delivery.BasicProperties), stoppingToken);
            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, stoppingToken);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            // Not even the retry or dead-letter step worked, so the message goes back to the queue.
            logger.LogError(exception, "Message could not be handled; it stays on the queue");
            await Task.Delay(Pause, stoppingToken);
            await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true, stoppingToken);
        }
    }

    private static int Attempt(IReadOnlyBasicProperties properties) =>
        properties.Headers?.TryGetValue(RabbitPublisher.AttemptHeader, out var value) == true && value is int attempt
            ? attempt
            : 1;
}
