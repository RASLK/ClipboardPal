using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ClipboardPal.Core.Models;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>A raw framework show leaves the panel hidden until an explicit panel action.</summary>
    [Fact]
    public Task DesktopLifetimeShowWithoutPanelRequestKeepsItHidden() =>
        WithPanelAsync(SampleCards(1), async (window, _, _, platform, _) =>
        {
            window.HidePanel();
            window.Show();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.False(window.IsVisible);
            Assert.False(window.IsPanelOnScreen);
            Assert.False(platform.PanelVisible);
            window.ShowPanel();
            await SettleLayoutAsync(window);
            Assert.True(window.IsVisible);
            Assert.True(SearchBox(window).IsFocused);
        });

    /// <summary>A visible panel gives up native quick slots on deactivation and reclaims them on hotkey activation.</summary>
    [Fact]
    public Task VisibleUnfocusedPanelReleasesSlotsUntilItIsReactivated() =>
        WithPanelAsync(SampleCards(3), async (window, model, settings, platform, token) =>
        {
            settings.HidePopupOnOutsideClick = false;
            settings.QuickSlotsEnabled = true;
            settings.QuickSlotAction = ClipAction.Copy;
            await WaitForContextPaletteAsync(() => !model.IsSearching && model.FilteredItems.Count == 3, token);
            platform.ChangeQuickChord(true);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.NotNull(model.ItemFromSlot(3));
            var deactivate = typeof(WindowBase).GetMethod("HandleDeactivated", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(deactivate);
            deactivate.Invoke(window, null);
            Assert.True(window.IsVisible);
            Assert.False(window.IsActive);
            Assert.False(platform.PanelVisible);
            Assert.Null(model.ItemFromSlot(3));
            platform.PressQuickSlot(3);
            Assert.Empty(platform.CopiedText);

            window.TogglePanel();
            await SettleLayoutAsync(window);
            Assert.True(window.IsActive);
            Assert.True(platform.PanelVisible);
            await WaitForContextPaletteAsync(() => !model.IsSearching && model.FilteredItems.Count == 3, token);
            platform.ChangeQuickChord(true);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            platform.PressQuickSlot(3);
            await WaitForContextPaletteAsync(() => platform.CopiedText.Count == 1, token);
            Assert.Equal("synthetic 002", Assert.Single(platform.CopiedText));
        });

    /// <summary>The draft editor opened from the palette cannot accept another copy during quit.</summary>
    [Fact]
    public Task StoppingClosesThePaletteDraftBeforeItCanCopy()
    {
        var cards = SampleCards(1);
        cards[0].Text = "{\"synthetic\":1}";
        return WithPanelAsync(cards, async (window, model, _, platform, token) =>
        {
            await OpenContextPaletteAsync(window, model.Loc["tools.action.FormatJson"], token);
            Press(window, Key.Enter, PhysicalKey.Enter);
            var tools = Assert.IsType<TextToolsWindow>(window.ToolsEditor);
            var copy = tools.GetControl<Button>("CopyButton");
            await WaitForContextPaletteAsync(() => copy.IsEnabled, token);
            var click = Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (tools.IsVisible)
                {
                    copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            }, DispatcherPriority.Background);

            await window.StopClipActionsAsync().WaitAsync(token);
            await click;
            Assert.False(tools.IsVisible);
            Assert.Null(window.ToolsEditor);
            Assert.Empty(platform.CopiedText);
        });
    }

    /// <summary>Exercises region loading before and after the initiating panel loses ownership.</summary>
    /// <param name="loadBeforeReopen">Whether the image read completes while the initiating panel still owns the request</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RegionPickerOpensOnlyForItsInitiatingPanel(bool loadBeforeReopen)
    {
        using var cards = new ComparisonCards(withOcr: false);
        using var diagnostics = new AppDiagnostics();
        var image = await File.ReadAllBytesAsync(cards.Items[0].ImagePath!);
        var read = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        await WithPanelAsync(
            samples: cards.Items,
            test: async (window, model, _, platform, token) =>
        {
            var request = window.StartRegionOcrAsync(model.FilteredItems[0]);
            Assert.False(request.IsCompleted);
            if (loadBeforeReopen)
            {
                read.SetResult(image);
                while (window.RegionPicker is null)
                {
                    await Task.Delay(10, token);
                }
                Assert.False(window.IsVisible);
                window.RegionPicker.Close();
                await request.WaitAsync(token);
                window.ShowPanel();
            }
            else
            {
                window.HidePanel();
                window.ShowPanel();
                // Simulate a source that returns its pixels even though cancellation has already been requested.
                read.SetResult(image);
                await request.WaitAsync(token);
            }
            await SettleLayoutAsync(window);

            Assert.True(window.IsVisible);
            Assert.True(SearchBox(window).IsFocused);
            Assert.Null(window.RegionPicker);
            Assert.Empty(platform.CopiedText);
            var load = Assert.Single(diagnostics.Snapshot().RecentOperations, entry => entry.Stage == DiagnosticStage.RegionLoad);
            Assert.Equal(loadBeforeReopen ? DiagnosticReason.Completed : DiagnosticReason.Cancelled, load.Reason);
        },
            panelDiagnostics: diagnostics,
            readRegionImage: (_, _) => read.Task);
    }

    /// <summary>Expires a clipboard write without allowing its late receipt to paste or hide a reopened panel.</summary>
    [Fact]
    public async Task LateClipboardReceiptCannotHideOrPasteIntoTheNextPanel()
    {
        using var diagnostics = new AppDiagnostics();
        await WithPanelAsync(
            samples: SampleCards(2),
            test: async (window, model, settings, platform, token) =>
        {
            settings.HidePopupAfterPaste = true;
            var blocked = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            platform.PendingText = blocked;
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Equal("synthetic 000", Assert.Single(platform.CopiedText));
            while (!diagnostics.Snapshot().RecentOperations.Any(entry => entry.Reason == DiagnosticReason.TimedOut))
            {
                await Task.Delay(10, token);
            }
            var timeout = Assert.Single(diagnostics.Snapshot().RecentOperations, entry => entry.Reason == DiagnosticReason.TimedOut);
            Assert.Equal(DiagnosticStage.ClipClipboard, timeout.Stage);
            Assert.True(window.IsVisible);

            window.HidePanel();
            window.ShowPanel();
            await SettleLayoutAsync(window);
            settings.HidePopupAfterPaste = false;
            platform.PendingText = null;
            model.SelectItem(model.FilteredItems[1]);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Single(platform.CopiedText);
            blocked.SetResult(1);
            await platform.PasteCompleted.WaitAsync(token);
            Assert.Equal(1, platform.PasteCount);
            Assert.Equal(["synthetic 000", "synthetic 001"], platform.CopiedText);
            Assert.True(window.IsVisible);
        },
            panelDiagnostics: diagnostics,
            clipActionTimeout: TimeSpan.FromMilliseconds(250));
    }

    /// <summary>Closing the window revokes both the outstanding read and any attempt to show it again.</summary>
    [Fact]
    public async Task ClosingThePanelRevokesAnUnfinishedRegionLoad()
    {
        using var cards = new ComparisonCards(withOcr: false);
        using var diagnostics = new AppDiagnostics();
        var read = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        await WithPanelAsync(
            samples: cards.Items,
            test: async (window, model, _, platform, token) =>
        {
            var request = window.StartRegionOcrAsync(model.FilteredItems[0]);
            Assert.False(request.IsCompleted);
            window.Close();
            await request.WaitAsync(token);
            read.SetResult([0]);
            window.ShowPanel();
            Assert.False(window.IsPanelOnScreen);
            Assert.False(window.IsVisible);
            Assert.False(platform.PanelVisible);
            Assert.Null(window.RegionPicker);
            Assert.Contains(diagnostics.Snapshot().RecentOperations, entry => entry.Stage == DiagnosticStage.PanelClose);
        },
            panelDiagnostics: diagnostics,
            readRegionImage: (_, _) => read.Task);
    }

    /// <summary>A new region request owns its picker while the cancelled older read is still outstanding.</summary>
    [Fact]
    public async Task ASecondRegionRequestCanOpenBeforeTheRevokedReadCompletes()
    {
        using var cards = new ComparisonCards(withOcr: false);
        using var diagnostics = new AppDiagnostics();
        var image = await File.ReadAllBytesAsync(cards.Items[0].ImagePath!);
        var oldRead = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var nextRead = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = new Queue<Task<byte[]>>([oldRead.Task, nextRead.Task]);
        await WithPanelAsync(
            samples: cards.Items,
            test: async (window, model, _, platform, token) =>
        {
            var oldRequest = window.StartRegionOcrAsync(model.FilteredItems[0]);
            window.HidePanel();
            window.ShowPanel();
            // Admit the next request in the same dispatcher turn as the reopen, while the old read is still pending.
            var nextRequest = window.StartRegionOcrAsync(model.FilteredItems[0]);
            var handoff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.PropertyChanged += ObservePickerHandoff;
            try
            {
                Assert.Empty(reads);
                // Headless posts deactivation and activation to Input. Release pixels once the reopened panel owns focus.
                await SettleLayoutAsync(window);
                Assert.True(window.IsVisible);
                Assert.True(window.IsActive);
                Assert.True(platform.PanelVisible);
                Assert.False(nextRequest.IsCompleted, "The new region request ended before its image became available.");
                nextRead.SetResult(image);

                var finished = await Task.WhenAny(handoff.Task, nextRequest).WaitAsync(token);
                if (finished == nextRequest)
                {
                    await nextRequest;
                    Assert.Fail("The new region request ended before opening its picker.");
                }
                var picker = Assert.IsType<RegionPickerWindow>(window.RegionPicker);
                Assert.True(picker.IsVisible);
                Assert.False(oldRead.Task.IsCompleted);
                oldRead.SetResult(image);
                await oldRequest.WaitAsync(token);
                Assert.Same(picker, window.RegionPicker);
                Assert.Empty(platform.CopiedText);
                Assert.Contains(diagnostics.Snapshot().RecentOperations, entry =>
                    entry.Stage == DiagnosticStage.RegionLoad && entry.Reason == DiagnosticReason.Cancelled);
            }
            finally
            {
                window.PropertyChanged -= ObservePickerHandoff;
                nextRead.TrySetCanceled();
                oldRead.TrySetResult(image);
                window.RegionPicker?.Close();
            }
            await nextRequest.WaitAsync(token);

            /// <summary>Signals when the reopened panel yields to the picker on the UI dispatcher.</summary>
            /// <param name="sender">Panel raising the visibility change</param>
            /// <param name="change">Property change that marks the panel as hidden</param>
            void ObservePickerHandoff(object? sender, AvaloniaPropertyChangedEventArgs change)
            {
                if (change.Property == Visual.IsVisibleProperty && !window.IsVisible)
                {
                    handoff.TrySetResult();
                }
            }
        },
            panelDiagnostics: diagnostics,
            readRegionImage: (_, _) => reads.Dequeue());
    }

    /// <summary>Delays an outside-click callback past a full hide and reopen, then sends a current click.</summary>
    [Fact]
    public Task AnOutsidePressCannotDismissAnotherPanelSession() =>
        WithPanelAsync(SampleCards(1), async (window, _, settings, platform, token) =>
        {
            settings.HidePopupOnOutsideClick = true;
            // Both the original and reopened windows must be past the tray-click grace period.
            await Task.Delay(650, token);
            platform.ClickOutside();
            window.HidePanel();
            window.ShowPanel();
            Thread.Sleep(650);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.True(window.IsVisible);
            platform.ClickOutside();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.False(window.IsVisible);
        });
}
