using System.Diagnostics;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Cabazure.Messaging.Diagnostics;
using Cabazure.Messaging.ServiceBus.Internal;
using Microsoft.Extensions.Logging;

namespace Cabazure.Messaging.ServiceBus.Tests.Internal;

public class ServiceBusProcessorServiceTracingTests
{
    public record TMessage(string Data);
    public class TProcessor : IMessageProcessor<TMessage>
    {
        public virtual Task ProcessAsync(TMessage message, MessageMetadata metadata, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private readonly string entityPath = Guid.NewGuid().ToString();
    private readonly TProcessor processor = Substitute.For<TProcessor>();
    private readonly IServiceBusProcessor client = Substitute.For<IServiceBusProcessor>();
    private readonly ServiceBusProcessorService<TMessage, TProcessor> sut;

    private Func<ProcessMessageEventArgs, Task>? handler;

    public ServiceBusProcessorServiceTracingTests()
    {
        client
            .When(c => c.ProcessMessageAsync += Arg.Any<Func<ProcessMessageEventArgs, Task>>())
            .Do(c => handler = c.Arg<Func<ProcessMessageEventArgs, Task>>());

        sut = new ServiceBusProcessorService<TMessage, TProcessor>(
            Substitute.For<ILogger<TProcessor>>(),
            processor,
            client,
            JsonSerializerOptions.Default,
            []);
    }

    private ProcessMessageEventArgs CreateArgs(
        CancellationToken cancellationToken)
    {
        var receiver = Substitute.For<ServiceBusReceiver>();
        receiver.EntityPath.Returns(entityPath);
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromObjectAsJson(new TMessage("a")),
            messageId: "message-1",
            deliveryCount: 2);

        return new ProcessMessageEventArgs(message, receiver, cancellationToken);
    }

    [Fact]
    public async Task Should_Trace_Message()
    {
        using var collector = new ActivityCollector(entityPath);
        await sut.StartAsync(TestContext.Current.CancellationToken);

        client.ProcessMessageAsync += Raise.Event<Func<ProcessMessageEventArgs, Task>>(CreateArgs(TestContext.Current.CancellationToken));

        var activity = collector.Activities.Single();
        activity.DisplayName.Should().Be($"process {entityPath}");
        activity.Kind.Should().Be(ActivityKind.Consumer);
        activity.Status.Should().Be(ActivityStatusCode.Unset);
        activity.GetTagItem(MessagingTags.System).Should().Be("servicebus");
        activity.GetTagItem(MessagingTags.MessageId).Should().Be("message-1");
        activity.GetTagItem(MessagingTags.ServiceBusDeliveryCount).Should().Be(2);
    }

    [Fact]
    public async Task Should_Mark_Failed_Message_And_Rethrow()
    {
        using var collector = new ActivityCollector(entityPath);
        var exception = new InvalidOperationException("Boom");
        processor
            .ProcessAsync(default!, default!, TestContext.Current.CancellationToken)
            .ReturnsForAnyArgs(Task.FromException(exception));
        await sut.StartAsync(TestContext.Current.CancellationToken);

        var act = () => InvokeHandlerAsync(CreateArgs(TestContext.Current.CancellationToken));

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(exception);
        var activity = collector.Activities.Single();
        activity.Status.Should().Be(ActivityStatusCode.Error);
        activity.GetTagItem(MessagingTags.ErrorType).Should().Be(typeof(InvalidOperationException).FullName);
    }

    [Fact]
    public async Task Should_Not_Mark_Message_Failed_When_Stopping()
    {
        using var collector = new ActivityCollector(entityPath);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        processor
            .ProcessAsync(default!, default!, TestContext.Current.CancellationToken)
            .ReturnsForAnyArgs(Task.FromCanceled(cts.Token));
        await sut.StartAsync(TestContext.Current.CancellationToken);

        var act = () => InvokeHandlerAsync(CreateArgs(cts.Token));

        await act.Should().ThrowAsync<OperationCanceledException>();
        collector.Activities.Single().Status.Should().Be(ActivityStatusCode.Unset);
    }

    // Raise.Event does not return the handler's task, so call the subscribed handler directly.
    private Task InvokeHandlerAsync(ProcessMessageEventArgs args)
        => handler!.Invoke(args);
}
