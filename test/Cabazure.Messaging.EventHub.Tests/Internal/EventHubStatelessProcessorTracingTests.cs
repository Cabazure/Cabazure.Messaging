using System.Diagnostics;
using System.Text.Json;
using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Consumer;
using Cabazure.Messaging.Diagnostics;
using Cabazure.Messaging.EventHub.Internal;
using Dasync.Collections;
using Microsoft.Extensions.Logging;

namespace Cabazure.Messaging.EventHub.Tests.Internal;

public class EventHubStatelessProcessorTracingTests
{
    public record TMessage(string Data);
    public class TProcessor : IMessageProcessor<TMessage>, IProcessErrorHandler
    {
        public virtual Task ProcessAsync(TMessage message, MessageMetadata metadata, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public virtual Task ProcessErrorAsync(Exception exception, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private readonly string eventHubName = Guid.NewGuid().ToString();
    private readonly TProcessor processor = Substitute.For<TProcessor>();

    private async Task ProcessAsync(params EventData[] data)
    {
        using var cts = new CancellationTokenSource();
        var client = Substitute.For<IEventHubConsumerClient>();
        client.EventHubName.Returns(eventHubName);
        client.ConsumerGroup.Returns("consumer-group");
        client
            .GetPartitionIdsAsync(TestContext.Current.CancellationToken)
            .ReturnsForAnyArgs(["2"]);
        var partition = EventHubsModelFactory.PartitionContext(
            "namespace", eventHubName, "consumer-group", "2");
        client
            .ReadEventsFromPartitionAsync(default!, default, default, TestContext.Current.CancellationToken)
            .ReturnsForAnyArgs(
                _ => data.Select(d => new PartitionEvent(partition, d)).ToAsyncEnumerable(),
                _ =>
                {
                    // Stop once all events are processed.
                    cts.Cancel();
                    return Array.Empty<PartitionEvent>().ToAsyncEnumerable();
                });

        await using var sut = new EventHubStatelessProcessor<TMessage, TProcessor>(
            client,
            Substitute.For<ILogger<TProcessor>>(),
            processor,
            JsonSerializerOptions.Default,
            null,
            []);
        await sut.StartProcessingAsync(cts.Token);
        await sut.ExecuteTask!;
    }

    // The processor continues from the offset of the last event, so it must have one.
    private static EventData CreateEvent(string messageId)
    {
        var data = EventHubsModelFactory.EventData(
            BinaryData.FromObjectAsJson(new TMessage(messageId)),
            offsetString: messageId);
        data.MessageId = messageId;
        return data;
    }

    [Fact]
    public async Task Should_Trace_Each_Message()
    {
        using var collector = new ActivityCollector(eventHubName);

        await ProcessAsync(
            CreateEvent("a"),
            CreateEvent("b"));

        collector.Activities
            .Select(a => a.GetTagItem(MessagingTags.MessageId))
            .Should().Equal("a", "b");
        collector.Activities.Should().AllSatisfy(a =>
        {
            a.Kind.Should().Be(ActivityKind.Consumer);
            a.GetTagItem(MessagingTags.ConsumerGroupName).Should().Be("consumer-group");
            a.GetTagItem(MessagingTags.PartitionId).Should().Be("2");
        });
    }

    [Fact]
    public async Task Should_Mark_Failed_Message_And_Handle_Error_Within_Its_Trace()
    {
        using var collector = new ActivityCollector(eventHubName);
        Activity? errorActivity = null;
        processor
            .ProcessAsync(default!, default!, TestContext.Current.CancellationToken)
            .ReturnsForAnyArgs(Task.FromException(new InvalidOperationException("Boom")));
        processor
            .ProcessErrorAsync(default!, TestContext.Current.CancellationToken)
            .ReturnsForAnyArgs(_ =>
            {
                errorActivity = Activity.Current;
                return Task.CompletedTask;
            });

        await ProcessAsync(CreateEvent("a"));

        var activity = collector.Activities.Single();
        activity.Status.Should().Be(ActivityStatusCode.Error);
        errorActivity.Should().BeSameAs(activity);
    }
}
