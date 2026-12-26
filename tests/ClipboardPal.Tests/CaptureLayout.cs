using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;

namespace ClipboardPal.Tests;

/// <summary>Waits for the headless compositor to display a requested client size before routing pointer input.</summary>
internal static class CaptureLayout
{
    /// <summary>Layout bounds can already describe the new window while the hit-test scene still holds the old frame.</summary>
    internal static async Task ResizeAsync(Window window, int width, int height, CancellationToken token)
    {
        window.Width = width;
        window.Height = height;
        var target = new Size(width, height);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            using var frame = window.CaptureRenderedFrame();
            if (window.ClientSize == target && frame?.PixelSize == PixelSize.FromSize(target, window.RenderScaling))
            {
                // SizeChanged also adjusts the toolbar and footer. Wait for this second pass to reach input routing.
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                var compositor = ElementComposition.GetElementVisual(window)!.Compositor;
                await compositor.RequestCommitAsync().WaitAsync(token);
                return;
            }
        }
    }
}
