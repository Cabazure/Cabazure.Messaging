using System.Runtime.CompilerServices;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Cabazure.Messaging.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Cabazure.Messaging.ServiceBus.Internal;

public class ServiceBusProcessorService<TMessage, TProcessor>(
    ILogger<TProcessor> logger,
    TProcessor processor,
    IServiceBusProcessor client,
    JsonSerializerOptions serializerOptions,
    List<Func<IReadOnlyDictionary<string, object>, bool>> filters)
    : IMessageProcessorService<TProcessor>
    , IHostedService
    where TProcessor : class, IMessageProcessor<TMessage>
{
    private static readonly object Handled = new();

    // Errors from processing are handled within the message's activity, and still rethrown so
    // the SDK abandons the message. The SDK then passes them to OnProcessErrorAsync again.
    private readonly ConditionalWeakTable<Exception, object> handledErrors = new();

    private bool isStarted;

    public bool IsRunning => isStarted && client.IsProcessing;

    public TProcessor Processor => processor;

    public async Task StartAsync(
           CancellationToken cancellationToken)
    {
        isStarted = true;
        client.ProcessMessageAsync += OnProcessMessageAsync;
        client.ProcessErrorAsync += OnProcessErrorAsync;

        await client.StartProcessingAsync(cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        isStarted = false;
        await client.StopProcessingAsync(cancellationToken);

        client.ProcessMessageAsync -= OnProcessMessageAsync;
        client.ProcessErrorAsync -= OnProcessErrorAsync;
    }

    private async Task OnProcessMessageAsync(ProcessMessageEventArgs args)
    {
        if (!filters.TrueForAll(f => f.Invoke(args.Message.ApplicationProperties)))
        {
            return;
        }

        // When Azure SDK tracing is enabled, the Service Bus SDK traces each message as a child of
        // the context it was published in, so this is a child of that, and needs no link.
        using var activity = MessagingActivitySource.StartProcessActivity(
            "servicebus",
            args.EntityPath,
            typeof(TMessage),
            typeof(TProcessor),
            tags:
            [
                new(MessagingTags.MessageId, args.Message.MessageId),
                new(MessagingTags.ServiceBusDeliveryCount, args.Message.DeliveryCount),
            ]);

        try
        {
            var metadata = ServiceBusMetadata
                .Create(args.Message);

            var message = args.Message.Body
                .ToObjectFromJson<TMessage>(serializerOptions);

            await processor.ProcessAsync(
                message!,
                metadata,
                args.CancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !args.CancellationToken.IsCancellationRequested)
        {
            activity.SetFailed(ex);
            await HandleErrorAsync(ex, args.CancellationToken);
            handledErrors.Add(ex, Handled);

            // The SDK abandons the message, so it is delivered again.
            throw;
        }
    }

    private async Task OnProcessErrorAsync(ProcessErrorEventArgs args)
    {
        if (handledErrors.TryGetValue(args.Exception, out _))
        {
            return;
        }

        await HandleErrorAsync(
            args.Exception,
            args.CancellationToken);
    }

    private async Task HandleErrorAsync(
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
