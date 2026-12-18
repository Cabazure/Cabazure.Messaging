namespace Cabazure.Messaging.Diagnostics;

/// <summary>
/// Tags set on message processing activities. The <c>messaging.*</c> and <c>error.type</c> tags
/// follow the OpenTelemetry semantic conventions.
/// </summary>
public static class MessagingTags
{
    public const string System = "messaging.system";
    public const string OperationType = "messaging.operation.type";
    public const string DestinationName = "messaging.destination.name";
    public const string PartitionId = "messaging.destination.partition.id";
    public const string ConsumerGroupName = "messaging.consumer.group.name";
    public const string MessageId = "messaging.message.id";
    public const string ServiceBusDeliveryCount = "messaging.servicebus.message.delivery_count";
    public const string StorageQueueDequeueCount = "messaging.storagequeue.message.dequeue_count";
    public const string MessageType = "cabazure.message.type";
    public const string ProcessorType = "cabazure.processor.type";
    public const string ErrorType = "error.type";
}
