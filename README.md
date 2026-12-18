[![GitHub Actions Workflow Status](https://img.shields.io/github/actions/workflow/status/Cabazure/Cabazure.Messaging/.github%2Fworkflows%2Fci.yml)](https://github.com/Cabazure/Cabazure.Messaging/actions/workflows/ci.yml)
[![GitHub Release Date](https://img.shields.io/github/release-date/Cabazure/Cabazure.Messaging)](https://github.com/Cabazure/Cabazure.Messaging/releases)
[![NuGet Version](https://img.shields.io/nuget/v/Cabazure.Messaging.Abstractions?color=blue)](https://www.nuget.org/packages/Cabazure.Messaging.Abstractions)
[![NuGet Downloads](https://img.shields.io/nuget/dt/Cabazure.Messaging.Abstractions?color=blue)](https://www.nuget.org/stats/packages/Cabazure.Messaging.Abstractions?groupby=Version)

[![Branch Coverage](https://raw.githubusercontent.com/Cabazure/Cabazure.Messaging/main/.github/coveragereport/badge_branchcoverage.svg?raw=true)](https://github.com/Cabazure/Cabazure.Messaging/actions/workflows/ci.yml)
[![Line Coverage](https://raw.githubusercontent.com/Cabazure/Cabazure.Messaging/main/.github/coveragereport/badge_linecoverage.svg?raw=true)](https://github.com/Cabazure/Cabazure.Messaging/actions/workflows/ci.yml)
[![Method Coverage](https://raw.githubusercontent.com/Cabazure/Cabazure.Messaging/main/.github/coveragereport/badge_methodcoverage.svg?raw=true)](https://github.com/Cabazure/Cabazure.Messaging/actions/workflows/ci.yml)

# Cabazure.Messaging

Cabazure.Messaging is a set of libraries for handling message publishing and processing on Azure EventHub and ServiceBus.

The following packages are produced from this repository:
* **Cabazure.Messaging.Abstrations** - Publisher and processor abstractions
* **Cabazure.Messaging.EventHub** - Package for targeting Event Hub
* **Cabazure.Messaging.ServiceBus** - Package for targeting Service Bus

## Getting started

### 1. Add package reference

For targeting Azure Event Hub, add a reference to the `Cabazure.Messaging.EventHub` package. Please see the [Configure EventHub Connection](#2a-configure-eventhub-connection) section for how to setup the Event Hub package.

For targeting Azure Service Bus, add a reference to the `Cabazure.Messaging.ServiceBus` package. Please see the [Configure ServiceBus Connection](#2b-configure-servicebus-connection) section for how to setup the Service Bus package.

### 2a. Configure EventHub connection

Cabazure.Messaging.EventHub is configured by calling the `AddCabazureEventHub()` on the `IServiceCollection` during startup of your application, like this:

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddCabazureEventHub(b => b
    .Configure(o => o
        .WithSerializerOptions(JsonSerializerOptions.Web)
        .WithConnection(
            "eventhub1.servicebus.windows.net",
            new DefaultAzureCredential())
        .WithBlobStorage(
            new Uri("https://account1.blob.core.windows.net/container1"),
            new DefaultAzureCredential(),
            createIfNotExist: true)));
```

The `CabazureEventHubOptions` can also be configured using the `Microsoft.Extensions.Options` framework, by implementing `IConfigureOptions<CabazureEventHubOptions>`, and pass it to the `Configure<T>()` overload.

Multiple Event Hub connections are supported by passing a `connectionName` to the `AddCabazureEventHub()` method.

The Blob Storage configuration is only required if you need to run a message processor, as the storage is used for processor state.

An `EventHubProducerClientOptions` can optionally be set via `CabazureEventHubOptions.ProducerClientOptions` (or the `WithProducerClientOptions()` fluent method), which is passed through to the underlying `EventHubProducerClient` used by publishers on that connection. This is most commonly used to tune `RetryOptions` (e.g. increase `MaximumRetries`/`MaximumDelay`) so publishing can ride out sustained Event Hub throttling (`ServiceBusy`) instead of failing after the SDK's default retry envelope is exhausted:

```csharp
builder.Services.AddCabazureEventHub(b => b
    .Configure(o => o
        .WithConnection(
            "eventhub1.servicebus.windows.net",
            new DefaultAzureCredential())
        .WithProducerClientOptions(new EventHubProducerClientOptions
        {
            RetryOptions = new EventHubsRetryOptions
            {
                MaximumRetries = 10,
                MaximumDelay = TimeSpan.FromSeconds(30),
            },
        })));
```


### 2b. Configure ServiceBus connection

Cabazure.Messaging.ServiceBus is configured by calling the `AddCabazureServiceBus()` on the `IServiceCollection` during startup of your application, like this:

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddCabazureServiceBus(b => b
    .Configure(o => o
        .WithSerializerOptions(JsonSerializerOptions.Web)
        .WithConnection(
            "servicebus1.servicebus.windows.net",
            new DefaultAzureCredential()));
```

The `CabazureServiceBusOptions` can also be configured using the `Microsoft.Extensions.Options` framework, by implementing `IConfigureOptions<CabazureServiceBusOptions>`, and pass it to the `Configure<T>()` overload.

Multiple Service Bus connections are supported by passing a `connectionName` to the `AddCabazureServiceBus()` method.

### 3. Add a Publisher

To add a message publisher, the `AddPublisher<TMessage>()` method is called on the `EventHubBuilder` or `ServiceBusBuilder`, like this:

```csharp
// Event Hub publisher
builder.Services.AddCabazureEventHub(b => b
    .AddPublisher<MyEvent>("eventHub1");

// Service Bus publisher
builder.Services.AddCabazureServiceBus(b => b
    .AddPublisher<MyEvent>("topic1");
```

This will register an `IMessagePublisher<MyEvent>` service in the dependency injection container, allowing you to publish `MyEvent` messages using the `PublishAsync()` methods.

An optional builder can be passed to the `AddPublisher<TMessage>()` method. This can be used to setup default properties and partition key used when publishing, like this:

```csharp
// Event Hub publisher
builder.Services.AddCabazureEventHub(b => b
    .AddPublisher<MyEvent>("eventHub1",
    b => b
      .WithPartitionKey(m => m.PartitionKey)
      .WithProperty("Property1", m => m.Property1));

// Service Bus publisher
builder.Services.AddCabazureServiceBus(b => b
    .AddPublisher<MyEvent>("topic1",
    b => b
      .WithPartitionKey(m => m.PartitionKey)
      .WithProperty("Property1", m => m.Property1));
```

Properties and partition key can also be specified using the `PublishingOptions` that can be passed to the `IMessagePublisher<TMessage>.PublishAsync()` method when publishing messages.

### 4. Add a Processor

To add a processor, the `IMessageProcessor<TMessage>` should be implemented and registered by calling the `AddProcessor<TMessage, TProcessor>()` method on the `EventHubBuilder` or `ServiceBusBuilder`, like this:

```csharp
// Event Hub publisher
builder.Services.AddCabazureEventHub(b => b
    .AddProcessor<MyEvent, MyEventProcessor>(
        "eventhub1"
        "consumerGroup1");

// Service Bus publisher
builder.Services.AddCabazureServiceBus(b => b
    .AddProcessor<MyEvent, MyEventProcessor>(
        "topic1",
        "subscription1");
```

This will register an `IHostedService` that will start up with the application, and pass deserialized `MyEvent` messages to the `MyEventProcessor`.

If needed, the processor can be started and stopped by using the registered `IMessageProcessorService<MyEventProcessor>` service.

An optional builder can be passed to the `AddProcessor<TMessage, TProcessor>()` method. This can be used to configure processor options and configure property-based filters, like this:

```csharp
// Event Hub publisher
builder.Services.AddCabazureEventHub(b => b
    .AddProcessor<MyEvent, MyEventProcessor>(
        "eventhub1"
        "consumerGroup1",
        b => b
          .WithProcessorOptions(new EventProcessorClientOptions
          {
              PrefetchCount = 300,
          })
          .WithFilter(p => p.TryGetValue("Property1", out var v) && v is "Value1")));

// Service Bus publisher
builder.Services.AddCabazureServiceBus(b => b
    .AddProcessor<MyEvent, MyEventProcessor>(
        "topic1",
        "subscription1",
        b => b
          .WithProcessorOptions(new ServiceBusProcessorOptions
          {
              MaxConcurrentCalls = 16,
              PrefetchCount = 64,
          })
          .WithFilter(p => p.TryGetValue("Property1", out var v) && v is "Value1")));
```

#### Error handling and cancellation

When a processor throws an exception, the error is logged as a warning, or passed to the processor if it implements `IProcessErrorHandler`.

For Event Hub processors, both checkpointed and stateless, the `CancellationToken` passed to `ProcessAsync` is canceled when processing stops. For checkpointed processors, that also happens when another instance takes over the partition while a new version rolls out. An `OperationCanceledException` thrown after that point is not treated as an error. A checkpointed processor abandons the rest of the batch and writes no checkpoint, so the next owner of the partition resumes from the last checkpoint. Cancellation while the checkpoint is being written is handled the same way.

#### Tracing

Processors start an activity for each message they process, from the `Cabazure.Messaging` activity source. Logs written and outgoing calls made while processing a message then share its trace, including the warning logged when processing fails or the call to `IProcessErrorHandler`. Add the source to OpenTelemetry to record the activities:

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddSource(MessagingActivitySource.Name));
```

The activity is a consumer span named `process {destination}`, where the destination is the event hub, queue or Service Bus entity path. It is tagged with the [OpenTelemetry messaging attributes](https://opentelemetry.io/docs/specs/semconv/messaging/) `messaging.system`, `messaging.operation.type`, `messaging.destination.name` and `messaging.message.id`, along with `cabazure.message.type` and `cabazure.processor.type`. Event Hub activities are also tagged with the consumer group and partition id, Service Bus activities with the delivery count and Storage Queue activities with the dequeue count. When processing fails, the activity status is set to `Error` and `error.type` to the type of the exception. The exception itself is left to the log or `IProcessErrorHandler`, so it is not recorded twice. Messages skipped by a filter are not traced.

An activity is a child of the current activity, if there is one:

* **Event Hub processors** start it inside the Event Hubs SDK's activity for the batch. That activity links to the context each event was published in, and so does the activity for each event.
* **Service Bus processors** start it inside the Service Bus SDK's activity for the message, which is a child of the context the message was published in. A failed message is logged, or passed to `IProcessErrorHandler`, within the activity, and its exception is then rethrown so the SDK abandons the message.
* **Event Hub stateless processors** and **Storage Queue processors** have no SDK activity, so each message starts a new trace. Storage Queue messages carry no trace context to link to.

The SDK activities are only created when the Azure SDK's activity sources are enabled, as the Azure Monitor OpenTelemetry distro does.

#### Storage Queue processing retries

Storage Queue processors delete failed messages by default, after logging the error or calling `IProcessErrorHandler`. Opt in to queue redelivery with `WithRetryDelay`:

```csharp
builder.Services.AddCabazureStorageQueue(b => b
    .AddProcessor<MyEvent, MyEventProcessor>(
        "my-queue",
        b => b
            .WithRetryDelay(TimeSpan.FromMinutes(1))
            .WithMessageClaimDuration(TimeSpan.FromMinutes(5))));
```

When processing fails, the original message remains in the queue and its visibility is delayed by the configured interval, measured from failure handling. Successful messages are deleted normally. No replacement message is published, and the worker can process other messages during the delay. The retry delay must be between zero and seven days; it does not delay the initial delivery or change the message claim duration.

`WithMessageClaimDuration` sets how long a received message remains unavailable to other processors before it becomes eligible for redelivery. It defaults to Azure Queue Storage's 30 seconds and can be set from one second to seven days. Set it longer than the expected processing duration to reduce concurrent redelivery; a longer duration also delays redelivery if the worker stops unexpectedly. The claim does not renew automatically or limit how long processing can run.

Delivery is at least once, so processors must tolerate duplicates. There is no automatic dequeue limit or poison queue: failures can repeat until the message expires. Shutdown cancellation leaves the message unsettled without reporting a processing error. If scheduling the retry fails, that error propagates and the original message is not deleted.

## Samples

Please see the [samples](samples/) folder for sample implementation of publishers and processors targeting both [EventHub](samples/EventHub/) and [ServiceBus](samples/ServiceBus/).
