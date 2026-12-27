using Avalonia;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class HeadlessTestHostTests
{
    /// <summary>A late success cannot turn an expired scenario into a pass or start a cancelled scenario.</summary>
    [Fact]
    public async Task CancelledDispatchRejectsLateSuccessAndSkipsTheNextCallback()
    {
        var host = HeadlessTestHost.For<Application>();
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var calls = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.Dispatch<int>(async () =>
        {
            calls++;
            cancellation.Cancel();
            await Task.Yield();
            return 42;
        }, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.Dispatch(() => calls++, token));
        Assert.Equal(1, calls);
    }

    /// <summary>A timeout must leave the UI worker available for asynchronous cleanup and the next scenario.</summary>
    [Fact]
    public async Task CancellationDuringDispatchDrainsCleanupBeforeReusingTheWorker()
    {
        var host = HeadlessTestHost.For<Application>();
        using var cancellation = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var cleaned = false;
        var worker = 0;
        var dispatch = host.Dispatch(async () =>
        {
            worker = Environment.CurrentManagedThreadId;
            try
            {
                cancellation.CancelAfter(TimeSpan.FromMilliseconds(50));
                await Task.Delay(Timeout.Infinite, cancellation.Token);
            }
            finally
            {
                // Simulate disposal completing from an I/O thread after the cancellation tick.
                await Task.Delay(100, deadline.Token);
                Assert.Equal(worker, Environment.CurrentManagedThreadId);
                cleaned = true;
            }
        }, cancellation.Token);
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dispatch.WaitAsync(deadline.Token));
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.True(cleaned);
        await host.Dispatch(() => Assert.Equal(worker, Environment.CurrentManagedThreadId), deadline.Token)
            .WaitAsync(deadline.Token);
    }

    /// <summary>Exercise multiple application types on one worker and check that resources and exceptions never leak across cases.</summary>
    [Fact]
    public async Task IsolatedApplicationsSurviveRepeatedDispatchAndFailure()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var empty = HeadlessTestHost.For<Application>();
        var render = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        var worker = 0;
        var marker = new object();
        for (var index = 0; index < 24; index++)
        {
            var decorated = (index & 1) != 0;
            var host = decorated ? render : empty;
            var success = await host.Dispatch<bool>(async () =>
            {
                var app = Assert.IsAssignableFrom<Application>(Application.Current);
                Assert.Equal(decorated, app is FeedbackRenderTests.RenderApplication);
                Assert.False(app.Resources.ContainsKey(marker));
                app.Resources.Add(marker, new object());
                if (worker == 0)
                {
                    worker = Environment.CurrentManagedThreadId;
                }
                await Task.Yield();
                Assert.Equal(worker, Environment.CurrentManagedThreadId);
                Assert.Same(app, Application.Current);
                return true;
            }, timeout.Token);
            Assert.True(success);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => empty.Dispatch<bool>(async () =>
        {
            await Task.Yield();
            throw new InvalidOperationException("Synthetic failure after a dispatched continuation.");
        }, timeout.Token));
        await render.Dispatch(() =>
        {
            var app = Assert.IsType<FeedbackRenderTests.RenderApplication>(Application.Current);
            Assert.False(app.Resources.ContainsKey(marker));
        }, timeout.Token);
    }
}
