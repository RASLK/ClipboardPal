using Avalonia;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class HeadlessTestHostTests
{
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
