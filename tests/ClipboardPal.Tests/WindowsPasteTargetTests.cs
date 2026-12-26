using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class WindowsPasteTargetTests
{
    /// <summary>
    /// Checks that a window is eligible for paste only if both its handle and owning process match the saved target
    /// </summary>
    /// <param name="handle">Current window handle</param>
    /// <param name="processId">Current owning process identifier</param>
    /// <param name="expected">Whether the current window matches the target</param>
    [Theory]
    [InlineData(10, 20, true)]
    [InlineData(11, 20, false)]
    [InlineData(10, 21, false)]
    [InlineData(0, 0, false)]
    public void TheOriginalWindowAndItsOwningProcessMustBothMatch(int handle, int processId, bool expected)
    {
        using var target = new WindowsPasteTarget(Window: 10, ProcessId: 20);

        Assert.Equal(expected, target.Matches(handle, (uint)processId));
    }

    /// <summary>
    /// Checks that reactivation requires ClipboardPal in the foreground and the saved target process to still own its window
    /// </summary>
    /// <param name="foregroundProcessId">Current foreground process</param>
    /// <param name="targetProcessId">Current process that owns the target window</param>
    /// <param name="expected">Whether the application should attempt activation</param>
    [Theory]
    [InlineData(30, 20, true)]
    [InlineData(40, 20, false)]
    [InlineData(0, 20, false)]
    [InlineData(30, 40, false)]
    [InlineData(30, 0, false)]
    public void OnlyClipboardPalMayReactivateTheOriginalWindow(int foregroundProcessId, int targetProcessId, bool expected)
    {
        using var target = new WindowsPasteTarget(Window: 10, ProcessId: 20);

        Assert.Equal(expected, target.CanActivateFrom((uint)foregroundProcessId, (uint)targetProcessId, ownProcessId: 30));
    }
}
