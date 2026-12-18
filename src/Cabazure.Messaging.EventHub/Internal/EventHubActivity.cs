using System.Diagnostics;
using Azure.Messaging.EventHubs;
using Cabazure.Messaging.Diagnostics;

namespace Cabazure.Messaging.EventHub.Internal;

internal static class EventHubActivity
{
    /// <summary>
    /// Starts the activity for processing one event. The Event Hubs SDK traces a batch of
    /// events at most, so this links each event to the context it was published in.
    /// </summary>
    public static Activity? Start<TMessage, TProcessor>(
        EventData data,
        string eventHubName,
        string consumerGroup,
        string partitionId)
    {
        // Avoid reading the event's properties when nothing records the activity.
        if (!MessagingActivitySource.HasListeners())
        {
            return null;
        }

        return MessagingActivitySource.StartProcessActivity(
            "eventhubs",
            eventHubName,
            typeof(TMessage),
            typeof(TProcessor),
            MessagingActivitySource.GetPublishContext(data.Properties),
            [
                new(MessagingTags.ConsumerGroupName, consumerGroup),
                new(MessagingTags.PartitionId, partitionId),
                new(MessagingTags.MessageId, data.MessageId),
            ]);
    }
}
