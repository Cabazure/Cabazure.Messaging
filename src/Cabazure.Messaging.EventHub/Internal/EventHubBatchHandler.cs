using System.Diagnostics;
using System.Text.Json;
using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Primitives;
using Cabazure.Messaging.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Cabazure.Messaging.EventHub.Internal;

public interface IEventHubBatchHandler<TMessage, TProcessor>
{
    TProcessor Processor { get; }

    Task<EventData?> ProcessBatchAsync(
        IEnumerable<EventData> events,
        EventProcessorPartition partition,
        CancellationToken cancellationToken);

    Task ProcessErrorAsync(
        Exception exception,
        CancellationToken cancellationToken);
}

public class EventHubBatchHandler<TMessage, TProcessor>(
    ILogger<TProcessor> logger,
    TProcessor processor,
    JsonSerializerOptions serializerOptions,
    List<Func<IDictionary<string, object>, bool>> filters,
    string eventHubName,
    string consumerGroup)
    : IEventHubBatchHandler<TMessage, TProcessor>
    where TProcessor : IMessageProcessor<TMessage>
{
    public TProcessor Processor => processor;

    public async Task<EventData?> ProcessBatchAsync(
       IEnumerable<EventData> events,
       EventProcessorPartition partition,
       CancellationToken cancellationToken)
    {
        EventData? lastEvent = null;
        foreach (var evt in events.OrderBy(e => e.SequenceNumber))
        {
            lastEvent = evt;

            Activity? activity = null;
            try
            {
                if (!filters.TrueForAll(f => f.Invoke(evt.Properties)))
                {
                    continue;
                }

                activity = EventHubActivity.Start<TMessage, TProcessor>(
                    evt,
                    eventHubName,
                    consumerGroup,
                    partition.PartitionId);

                var message = evt.EventBody
                    .ToObjectFromJson<TMessage>(serializerOptions);

                if (message != null)
                {
                    var metadata = EventHubMetadata
                        .Create(evt, partition.PartitionId);

                    await processor
                        .ProcessAsync(
                            message,
                            metadata,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Partition processing is stopping; abandon the rest of the batch
                // so no checkpoint is written past unprocessed events.
                throw;
            }
            catch (Exception ex)
            {
                activity.SetFailed(ex);
                await ProcessErrorAsync(ex, cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                activity?.Dispose();
            }
        }

        return lastEvent;
    }

    public async Task ProcessErrorAsync(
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
}
