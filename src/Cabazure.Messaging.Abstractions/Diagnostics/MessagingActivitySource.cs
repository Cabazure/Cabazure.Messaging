using System.Diagnostics;

namespace Cabazure.Messaging.Diagnostics;

/// <summary>
/// Starts an activity for each message a processor handles, so that logs and outgoing calls
/// made while processing it share its trace, and a failed message is recorded as failed.
/// Add <see cref="Name"/> as a source to OpenTelemetry tracing to record the activities.
/// </summary>
public static class MessagingActivitySource
{
    /// <summary>The name of the <see cref="ActivitySource"/> used for message processing.</summary>
    public const string Name = "Cabazure.Messaging";

    private static readonly ActivitySource Source = new(
        Name,
        typeof(MessagingActivitySource).Assembly.GetName().Version?.ToString());

    /// <summary>
    /// Whether anything listens to the activities, so work needed only for tracing can be skipped.
    /// </summary>
    public static bool HasListeners()
        => Source.HasListeners();

    /// <summary>
    /// Starts a consumer activity for processing one message, as a child of the current
    /// activity if there is one. Returns <see langword="null"/> when nothing listens to it.
    /// </summary>
    /// <param name="messagingSystem">The messaging system, e.g. <c>eventhubs</c>.</param>
    /// <param name="destinationName">The event hub, queue or entity path the message came from.</param>
    /// <param name="messageType">The type the message is deserialized to.</param>
    /// <param name="processorType">The type of the processor handling the message.</param>
    /// <param name="link">The context the message was published in, if it carries one.</param>
    /// <param name="tags">Additional tags describing the message.</param>
    public static Activity? StartProcessActivity(
        string messagingSystem,
        string destinationName,
        Type messageType,
        Type processorType,
        ActivityContext link = default,
        IEnumerable<KeyValuePair<string, object?>>? tags = null)
    {
        if (!Source.HasListeners())
        {
            return null;
        }

        var allTags = new List<KeyValuePair<string, object?>>
        {
            new(MessagingTags.System, messagingSystem),
            new(MessagingTags.OperationType, "process"),
            new(MessagingTags.DestinationName, destinationName),
            new(MessagingTags.MessageType, messageType.Name),
            new(MessagingTags.ProcessorType, processorType.Name),
        };
        if (tags != null)
        {
            allTags.AddRange(tags);
        }

        return Source.StartActivity(
            $"process {destinationName}",
            ActivityKind.Consumer,
            parentContext: default,
            tags: allTags,
            links: link == default ? null : [new ActivityLink(link)]);
    }

    /// <summary>
    /// Marks the activity as failed. The exception itself is left to the error handler or log,
    /// so it is not recorded twice.
    /// </summary>
    public static void SetFailed(
        this Activity? activity,
        Exception exception)
    {
        if (activity == null)
        {
            return;
        }

        activity.SetStatus(ActivityStatusCode.Error, exception.Message);
        activity.SetTag(MessagingTags.ErrorType, exception.GetType().FullName);
    }

    /// <summary>
    /// Reads the context a message was published in from a W3C <c>traceparent</c> header or,
    /// failing that, a <c>Diagnostic-Id</c>, as the Azure SDKs add them to message properties.
    /// </summary>
    public static ActivityContext GetPublishContext(
        IEnumerable<KeyValuePair<string, object>> properties)
    {
        string? traceparent = null;
        string? diagnosticId = null;
        string? tracestate = null;
        foreach (var property in properties)
        {
            switch (property.Key)
            {
                case "traceparent":
                    traceparent = property.Value as string;
                    break;
                case "tracestate":
                    tracestate = property.Value as string;
                    break;
                case "Diagnostic-Id":
                    diagnosticId = property.Value as string;
                    break;
            }
        }

        return ActivityContext.TryParse(
            traceparent ?? diagnosticId,
            traceparent != null ? tracestate : null,
            out var context)
            ? context
            : default;
    }
}
