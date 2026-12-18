using System.Diagnostics;
using System.Text.Json;
using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Consumer;
using Cabazure.Messaging.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Cabazure.Messaging.EventHub.Internal;

public class EventHubStatelessProcessor<TMessage, TProcessor>(
    IEventHubConsumerClient client,
    ILogger<TProcessor> logger,
    TProcessor processor,
    JsonSerializerOptions serializerOptions,
    ReadEventOptions? readOptions,
    List<Func<IDictionary<string, object>, bool>> filters)
    : BackgroundService
    , IEventHubProcessor<TProcessor>
    , IAsyncDisposable
    where TProcessor : IMessageProcessor<TMessage>
{
    public string FullyQualifiedNamespace => client.FullyQualifiedNamespace;

    public string EventHubName => client.EventHubName;

    public string ConsumerGroup => client.ConsumerGroup;

    public TProcessor Processor => processor;

    public bool IsRunning { get; private set; }

    public Task StartProcessingAsync(CancellationToken cancellationToken)
        => StartAsync(cancellationToken);

    public Task StopProcessingAsync(CancellationToken cancellationToken)
        => StopAsync(cancellationToken);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        IsRunning = true;
        return base.StartAsync(cancellationToken);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        IsRunning = false;
        return base.StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Ensure background task is running asynchronously
            await Task.Yield();

            // Get all partition IDs
            var partitionIds = await client.GetPartitionIdsAsync(stoppingToken);

            // Process each partition in its own task to maintain per-partition ordering
            var partitionTasks = partitionIds
                .Select(partitionId => ProcessPartitionAsync(partitionId, stoppingToken))
                .ToArray();

            await Task.WhenAll(partitionTasks);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful shutdown
        }
        catch (Exception ex)
        {
            await ProcessErrorAsync(ex, stoppingToken);
        }
        finally
        {
            IsRunning = false;
        }
    }

    private async Task ProcessPartitionAsync(string partitionId, CancellationToken stoppingToken)
    {
        try
        {
            var eventPosition = EventPosition.Latest;
            while (!stoppingToken.IsCancellationRequested)
            {
                var events = client.ReadEventsFromPartitionAsync(
                    partitionId: partitionId,
                    startingPosition: eventPosition,
                    readOptions: readOptions,
                    cancellationToken: stoppingToken);

                var anyEventsProcessed = false;
                await foreach (var evt in events.WithCancellation(stoppingToken))
                {
                    anyEventsProcessed = true;
                    // Process sequentially within this partition
                    await ProcessMessageAsync(evt.Data, evt.Partition, stoppingToken);
                    // Update position to just after the processed event
                    eventPosition = EventPosition.FromOffset(evt.Data.OffsetString, isInclusive: false);
                }

                if (!anyEventsProcessed)
                {
                    // No events were processed, wait briefly before polling again
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful shutdown
        }
        catch (Exception ex)
        {
            await ProcessErrorAsync(ex, stoppingToken);
        }
    }

    private async Task ProcessMessageAsync(
        EventData data,
        PartitionContext partition,
        CancellationToken cancellationToken)
    {
        Activity? activity = null;
        try
        {
            if (!filters.TrueForAll(f => f.Invoke(data.Properties)))
            {
                return;
            }

            activity = EventHubActivity.Start<TMessage, TProcessor>(
                data,
                client.EventHubName,
                client.ConsumerGroup,
                partition.PartitionId);

            var message = data.EventBody
                .ToObjectFromJson<TMessage>(serializerOptions);

            var metadata = EventHubMetadata
                .Create(data, partition.PartitionId);

            await processor.ProcessAsync(
                message!,
                metadata,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Processor is stopping; let the partition loop end gracefully.
            throw;
        }
        catch (Exception exception)
        {
            activity.SetFailed(exception);
            await ProcessErrorAsync(
                exception,
                cancellationToken);
        }
        finally
        {
            activity?.Dispose();
        }
    }

    private async Task ProcessErrorAsync(
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (processor is IProcessErrorHandler handler)
        {
            await handler.ProcessErrorAsync(
                exception,
                cancellationToken);
        }
        else
        {
            logger.FailedToProcessMessage(
                typeof(TMessage).Name,
                typeof(TProcessor).Name,
                exception);
        }
    }

    public async ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        await client.DisposeAsync();
    }
}
