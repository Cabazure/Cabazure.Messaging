using System.Collections.Concurrent;
using System.Diagnostics;
using Cabazure.Messaging.Diagnostics;

namespace Cabazure.Messaging.StorageQueue.Tests;

/// <summary>
/// Collects the processing activities for one destination. Tests run in parallel, so each test
/// uses its own destination name to see only its own activities.
/// </summary>
internal sealed class ActivityCollector : IDisposable
{
    private readonly ConcurrentQueue<Activity> activities = new();
    private readonly ActivityListener listener;

    public ActivityCollector(string destinationName)
    {
        listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == MessagingActivitySource.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a =>
            {
                if (a.GetTagItem(MessagingTags.DestinationName) as string == destinationName)
                {
                    activities.Enqueue(a);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
    }

    public IReadOnlyList<Activity> Activities => [.. activities];

    public void Dispose() => listener.Dispose();
}
