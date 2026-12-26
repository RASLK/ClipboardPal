using ClipboardPal.Core.Abstractions;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class FeedbackBurstTests
{
    /// <summary>
    /// Checks that closely spaced statuses each appear once, in arrival order, with no pending exposure afterward
    /// </summary>
    [Fact]
    public void RapidResultsArePresentedOnceAndInArrivalOrder()
    {
        var presented = new List<FeedbackResult>();
        var exposures = new Queue<Action>();
        var shortenRequests = 0;
        var queue = new FeedbackResultQueue((result, exposed) =>
        {
            presented.Add(result);
            exposures.Enqueue(exposed);
        }, () => shortenRequests++);
        var first = new FeedbackResult(FeedbackKind.Success, new ScreenPoint(10, 20), null);
        var second = new FeedbackResult(FeedbackKind.Success, new ScreenPoint(30, 40), null);
        var third = new FeedbackResult(FeedbackKind.Failure, new ScreenPoint(50, 60), "Synthetic failure");

        queue.Enqueue(first, queue.Generation);
        Assert.Equal(0, shortenRequests);
        queue.Enqueue(first, queue.Generation);
        queue.Enqueue(second, queue.Generation);
        queue.Enqueue(third, queue.Generation);

        Assert.Equal(first, Assert.Single(presented));
        Assert.Equal(1, shortenRequests);
        exposures.Dequeue()();
        Assert.Equal([first, first], presented);
        Assert.Equal(2, shortenRequests);
        exposures.Dequeue()();
        Assert.Equal([first, first, second], presented);
        Assert.Equal(3, shortenRequests);
        exposures.Dequeue()();
        Assert.Equal([first, first, second, third], presented);
        Assert.Equal(3, shortenRequests);
        exposures.Dequeue()();
        Assert.False(queue.Holding);
        Assert.Empty(exposures);
        Assert.Equal([first, first, second, third], presented);
    }

    /// <summary>
    /// Checks that a new capture discards old queued and delayed statuses while preserving the new result
    /// </summary>
    [Fact]
    public void NextCaptureDiscardsPreviousQueuedAndDelayedStatusesOnly()
    {
        var presented = new List<FeedbackResult>();
        var exposures = new Queue<Action>();
        var queue = new FeedbackResultQueue((result, exposed) =>
        {
            presented.Add(result);
            exposures.Enqueue(exposed);
        }, () => { });
        var previous = new FeedbackResult(FeedbackKind.Success, new ScreenPoint(10, 20), null);
        var queued = new FeedbackResult(FeedbackKind.Failure, new ScreenPoint(30, 40), "Previous result");
        var next = new FeedbackResult(FeedbackKind.Success, new ScreenPoint(70, 80), null);
        var previousGeneration = queue.Generation;
        queue.Enqueue(previous, previousGeneration);
        queue.Enqueue(queued, previousGeneration);
        var previousExposure = exposures.Dequeue();

        long duringCaptureGeneration;
        using (queue.Suspend())
        {
            duringCaptureGeneration = queue.Generation;
            queue.Enqueue(queued, duringCaptureGeneration);
            Assert.Equal(previous, Assert.Single(presented));
        }
        queue.Enqueue(queued, previousGeneration);
        queue.Enqueue(queued, duringCaptureGeneration);
        queue.Enqueue(next, queue.Generation);
        previousExposure();

        Assert.Equal([previous, next], presented);
        Assert.True(queue.Holding);
        exposures.Dequeue()();
        Assert.False(queue.Holding);
        Assert.Empty(exposures);
        Assert.Equal([previous, next], presented);
    }
}
