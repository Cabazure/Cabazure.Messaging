using System.Diagnostics;
using System.Text.Json;
using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Primitives;
using Cabazure.Messaging.Diagnostics;
using Cabazure.Messaging.EventHub.Internal;
using Microsoft.Extensions.Logging;

namespace Cabazure.Messaging.EventHub.Tests.Internal;

public class EventHubBatchHandlerTracingTests
{
    public record TMessage(string Data);
    public class TProcessor : IMessageProcessor<TMessage>, IProcessErrorHandler
    {
        public virtual Task ProcessAsync(TMessage message, MessageMetadata metadata, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public virtual Task ProcessErrorAsync(Exception exception, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private readonly TProcessor processor = Substitute.For<TProcessor>();
    private readonly List<Func<IDictionary<string, object>, bool>> filters = [];
    private readonly string eventHubName = Guid.NewGuid().ToString();
    private readonly EventProcessorPartition partition = new TestPartition("3");

    private sealed class TestPartition : EventProcessorPartition
    {
        public TestPartition(string partitionId) => PartitionId = partitionId;
    }
    private readonly EventHubBatchHandler<TMessage, TProcessor> sut;

    public EventHubBatchHandlerTracingTests()
        => sut = new EventHubBatchHandler<TMessage, TProcessor>(
            Substitute.For<ILogger<TProcessor>>(),
            processor,
            JsonSerializerOptions.Default,
            filters,
            eventHubName,
            "consumer-group");

    private static EventData CreateEvent(
        string messageId,
        IDictionary<string, object>? properties = null)
    {
        var data = new EventData(BinaryData.FromObjectAsJson(new TMessage(messageId)))
        {
            MessageId = messageId,
        };
        foreach (var property in properties ?? new Dictionary<string, object>())
        {
            data.Properties[property.Key] = property.Value;
        }

        return data;
    }

    [Fact]
    public async Task Should_Trace_Each_Message()
    {
        using var collector = new ActivityCollector(eventHubName);

        await sut.ProcessBatchAsync(
            [CreateEvent("a"), CreateEvent("b")],
            partition,
            TestContext.Current.CancellationToken);

        collector.Activities.Should().HaveCount(2);
        collector.Activities.Should().AllSatisfy(a =>
        {
            a.DisplayName.Should().Be($"process {eventHubName}");
            a.Kind.Should().Be(ActivityKind.Consumer);
            a.Status.Should().Be(ActivityStatusCode.Unset);
            a.GetTagItem(MessagingTags.System).Should().Be("eventhubs");
            a.GetTagItem(MessagingTags.OperationType).Should().Be("process");
            a.GetTagItem(MessagingTags.ConsumerGroupName).Should().Be("consumer-group");
            a.GetTagItem(MessagingTags.PartitionId).Should().Be("3");
            a.GetTagItem(MessagingTags.MessageType).Should().Be(nameof(TMessage));
            a.GetTagItem(MessagingTags.ProcessorType).Should().Be(nameof(TProcessor));
        });
        collector.Activities
            .Select(a => a.GetTagItem(MessagingTags.MessageId))
            .Should().Equal("a", "b");
    }

    [Fact]
    public async Task Should_Be_Child_Of_Current_Activity()
    {
        using var collector = new ActivityCollector(eventHubName);
        using var batch = new Activity("batch").Start();

        await sut.ProcessBatchAsync(
            [CreateEvent("a")],
            partition,
            TestContext.Current.CancellationToken);

        collector.Activities.Single().ParentSpanId.Should().Be(batch.SpanId);
        collector.Activities.Single().TraceId.Should().Be(batch.TraceId);
    }

    [Theory]
    [InlineData("traceparent")]
    [InlineData("Diagnostic-Id")]
    public async Task Should_Link_To_Publish_Context(string header)
    {
        using var collector = new ActivityCollector(eventHubName);
        var publishContext = new ActivityContext(
            ActivityTraceId.CreateRandom(),
            ActivitySpanId.CreateRandom(),
            ActivityTraceFlags.Recorded);

        await sut.ProcessBatchAsync(
            [CreateEvent("a", new Dictionary<string, object>
            {
                [header] = $"00-{publishContext.TraceId}-{publishContext.SpanId}-01",
            })],
            partition,
            TestContext.Current.CancellationToken);

        var activity = collector.Activities.Single();
        activity.Links.Select(l => l.Context.SpanId).Should().Equal(publishContext.SpanId);
        activity.TraceId.Should().NotBe(publishContext.TraceId);
    }

    [Fact]
    public async Task Should_Not_Trace_Filtered_Messages()
    {
        using var collector = new ActivityCollector(eventHubName);
        filters.Add(p => p.ContainsKey("include"));

        await sut.ProcessBatchAsync(
            [CreateEvent("a"), CreateEvent("b", new Dictionary<string, object> { ["include"] = true })],
            partition,
            TestContext.Current.CancellationToken);

        collector.Activities
            .Select(a => a.GetTagItem(MessagingTags.MessageId))
            .Should().Equal("b");
    }

    [Fact]
    public async Task Should_Mark_Failed_Message_And_Handle_Error_Within_Its_Trace()
    {
        using var collector = new ActivityCollector(eventHubName);
        var exception = new InvalidOperationException("Boom");
        Activity? errorActivity = null;
        processor
            .ProcessAsync(default!, default!, TestContext.Current.CancellationToken)
            .ReturnsForAnyArgs(Task.FromException(exception));
        processor
            .ProcessErrorAsync(default!, TestContext.Current.CancellationToken)
            .ReturnsForAnyArgs(_ =>
            {
                errorActivity = Activity.Current;
                return Task.CompletedTask;
            });

        await sut.ProcessBatchAsync(
            [CreateEvent("a")],
            partition,
            TestContext.Current.CancellationToken);

        var activity = collector.Activities.Single();
        activity.Status.Should().Be(ActivityStatusCode.Error);
        activity.StatusDescription.Should().Be("Boom");
        activity.GetTagItem(MessagingTags.ErrorType).Should().Be(typeof(InvalidOperationException).FullName);
        errorActivity.Should().BeSameAs(activity);
    }
}
