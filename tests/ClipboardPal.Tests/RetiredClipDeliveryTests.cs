using System.Reflection;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    public enum PendingClipChange { Trim, Delete, Trash, LeaveQueue, SwitchSpace, Exclude, Move, MoveOutsidePage }

    /// <summary>Delays a real card click and verifies that only its surviving, eligible clip reaches the clipboard.</summary>
    [Theory]
    [InlineData(PendingClipChange.Trim)]
    [InlineData(PendingClipChange.Delete)]
    [InlineData(PendingClipChange.Trash)]
    [InlineData(PendingClipChange.LeaveQueue)]
    [InlineData(PendingClipChange.SwitchSpace)]
    [InlineData(PendingClipChange.Exclude)]
    [InlineData(PendingClipChange.Move)]
    [InlineData(PendingClipChange.MoveOutsidePage)]
    public Task RetiredClipDeliveryChecksDeferredCardClick(PendingClipChange change) =>
        WithPanelAsync(SampleCards(1), async (window, model, settings, platform, token) =>
        {
            settings.SkipTrash = change != PendingClipChange.Trash;
            settings.MaxHistoryItems = change == PendingClipChange.Trim ? 1 : 2;
            settings.MoveRecentToTop = true;
            settings.DoubleClickEnabled = true;
            settings.DoubleClickAction = ClipAction.PasteAsPlainText;
            settings.PermissionAccessibility = true;
            settings.QueueRemoveAfterPaste = false;
            settings.PopupItemLimit = change == PendingClipChange.MoveOutsidePage ? 1 : 2;
            await model.AwaitSearchAsync(token);
            var item = Assert.Single(model.FilteredItems);
            if (change == PendingClipChange.Exclude)
            {
                settings.HideExcludedAppHistory = true;
                item.SourceApp = "synthetic-private-app";
            }
            if (change == PendingClipChange.LeaveQueue)
            {
                model.ToggleQueueCommand.Execute(item);
                model.SetSpaceCommand.Execute(PanelSpace.Queue);
                await model.AwaitSearchAsync(token);
                await SettleLayoutAsync(window);
                Assert.Same(item, Assert.Single(model.FilteredItems));
            }

            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            var pending = ClickDeferredPaste(window);
            Assert.Empty(platform.CopiedText);
            if (change is PendingClipChange.Trim or PendingClipChange.Move or PendingClipChange.MoveOutsidePage)
            {
                model.AddCaptured(new ClipItem
                {
                    Type = ClipItemType.Text, Text = "incoming synthetic capture", Hash = "incoming-synthetic-capture",
                    CreatedAt = item.CreatedAt.AddSeconds(1)
                });
            }
            else if (change == PendingClipChange.SwitchSpace)
            {
                model.SetSpaceCommand.Execute(PanelSpace.Queue);
            }
            else if (change == PendingClipChange.Exclude)
            {
                settings.ExcludedApps = "synthetic-private-app";
            }
            else
            {
                model.DeleteCommand.Execute(item);
            }

            await model.AwaitSearchAsync(token);
            if (change is PendingClipChange.Move or PendingClipChange.MoveOutsidePage)
            {
                if (change == PendingClipChange.Move)
                {
                    Assert.Same(item, model.FilteredItems[1]);
                }
                else
                {
                    Assert.DoesNotContain(item, model.FilteredItems);
                    Assert.Contains(item, model.Items);
                }
                await pending.WaitAsync(token);
                Assert.Equal(item.Text, Assert.Single(platform.CopiedText));
                Assert.Equal(1, platform.PasteCount);
            }
            else
            {
                Assert.DoesNotContain(item, model.FilteredItems);
                Assert.Equal(change is PendingClipChange.LeaveQueue or PendingClipChange.SwitchSpace or PendingClipChange.Exclude,
                    model.Items.Contains(item));
                await pending.WaitAsync(token);
                Assert.Empty(platform.CopiedText);
                Assert.Equal(0, platform.PasteCount);
            }
        });

    /// <summary>Exercise the predicate a platform checks after waiting for focus and immediately before posting.</summary>
    [Theory]
    [InlineData(PendingClipChange.Trim)]
    [InlineData(PendingClipChange.Trash)]
    [InlineData(PendingClipChange.Delete)]
    [InlineData(PendingClipChange.LeaveQueue)]
    [InlineData(PendingClipChange.Exclude)]
    [InlineData(PendingClipChange.MoveOutsidePage)]
    public Task RetiredClipDeliveryRevokesTheNativePredicateBeforePost(PendingClipChange change) =>
        WithPanelAsync(SampleCards(1), async (window, model, settings, platform, token) =>
        {
            settings.SkipTrash = change != PendingClipChange.Trash;
            settings.MaxHistoryItems = change == PendingClipChange.Trim ? 1 : 2;
            settings.PopupItemLimit = 1;
            settings.MoveRecentToTop = true;
            settings.DoubleClickEnabled = true;
            settings.DoubleClickAction = ClipAction.PasteAsPlainText;
            settings.PermissionAccessibility = true;
            settings.HidePopupAfterPaste = true;
            var item = Assert.Single(model.Items);
            if (change == PendingClipChange.LeaveQueue)
            {
                model.ToggleQueueCommand.Execute(item);
                model.Space = PanelSpace.Queue;
            }
            if (change == PendingClipChange.Exclude)
            {
                item.SourceApp = "synthetic-private-app";
                settings.HideExcludedAppHistory = true;
            }
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            var result = new TaskCompletionSource<PasteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            platform.PendingPaste = result;
            var pending = ClickDeferredPaste(window);
            try
            {
                await platform.PasteCompleted.WaitAsync(token);
                var check = Assert.IsType<Func<bool>>(platform.PendingPasteIsCurrent);
                Assert.True(await Task.Run(check, token));
                Assert.False(window.IsPanelOnScreen);
                if (change is PendingClipChange.Trim or PendingClipChange.MoveOutsidePage)
                {
                    model.AddCaptured(new ClipItem { Text = "later", Hash = "later" });
                }
                else if (change == PendingClipChange.Exclude)
                {
                    settings.ExcludedApps = "synthetic-private-app";
                }
                else
                {
                    model.DeleteCommand.Execute(item);
                    if (change == PendingClipChange.Trash)
                    {
                        // Undo must not re-arm an earlier interaction.
                        Assert.True(model.TryUndoHistoryMove());
                    }
                }
                var canPost = await Task.Run(check, token);
                result.SetResult(canPost ? PasteResult.Posted : PasteResult.Rejected);
                await pending.WaitAsync(token);
                Assert.Equal(change == PendingClipChange.MoveOutsidePage, canPost);
                Assert.Equal(item.Text, Assert.Single(platform.CopiedText));
            }
            finally
            {
                result.TrySetResult(PasteResult.Rejected);
            }
        });

    /// <summary>When a tray move crosses a native post, only a confirmed paste consumes its original queue slot.</summary>
    [Theory]
    [InlineData(PasteResult.Posted)]
    [InlineData(PasteResult.Rejected)]
    public Task RetiredClipDeliveryCommitsOnlyThePostedMainQueueItemAfterUndo(PasteResult outcome) =>
        WithPanelAsync(SampleCards(2), async (window, model, settings, platform, token) =>
        {
            settings.SkipTrash = false;
            settings.DoubleClickEnabled = true;
            settings.DoubleClickAction = ClipAction.PasteAsPlainText;
            settings.PermissionAccessibility = true;
            settings.QueueRemoveAfterPaste = true;
            var original = model.Items.ToArray();
            foreach (var item in original)
            {
                model.ToggleQueueCommand.Execute(item);
            }
            model.Space = PanelSpace.Queue;
            await SettleLayoutAsync(window);
            var result = new TaskCompletionSource<PasteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            platform.PendingPaste = result;
            var pending = ClickDeferredPaste(window);
            try
            {
                await platform.PasteCompleted.WaitAsync(token);
                Assert.Equal(original[0].Text, Assert.Single(platform.CopiedText));
                window.RequestPanelClear(fromTray: true);
                Assert.Empty(model.Items);
                result.SetResult(outcome);
                await pending.WaitAsync(token);
                Assert.True(model.TryUndoHistoryMove());
                Assert.Equal(original, model.Items);
                Assert.Equal(outcome == PasteResult.Posted ? original[1..] : original, model.FilteredItems);
            }
            finally
            {
                result.TrySetResult(PasteResult.Rejected);
            }
        });

    /// <summary>Keeps an accepted clipboard write while stopping a native paste that has yet to start.</summary>
    [Fact]
    public Task RetiredClipDeliveryStopsAutomaticPasteAfterClipboardWrite() =>
        WithPanelAsync(SampleCards(1), async (window, model, settings, platform, token) =>
        {
            settings.SkipTrash = true;
            settings.DoubleClickEnabled = true;
            settings.DoubleClickAction = ClipAction.PasteAsPlainText;
            settings.PermissionAccessibility = true;
            var item = Assert.Single(model.Items);
            var timestamp = item.CreatedAt;
            var receipt = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            platform.PendingText = receipt;
            var pending = ClickDeferredPaste(window);
            try
            {
                while (platform.CopiedText.Count == 0)
                {
                    await Task.Delay(5, token);
                }
                Assert.Equal(item.Text, Assert.Single(platform.CopiedText));
                Assert.False(pending.IsCompleted);
                model.DeleteCommand.Execute(item);
                receipt.SetResult(1);
                await pending.WaitAsync(token);
                Assert.Empty(model.Items);
                Assert.Equal(item.Text, Assert.Single(platform.CopiedText));
                Assert.Empty(platform.DispatchedFields);
                Assert.Equal(timestamp, item.CreatedAt);
            }
            finally
            {
                receipt.TrySetCanceled();
            }
        });

    /// <summary>Completes the original queue update after the native paste posts and the clip is retired.</summary>
    [Fact]
    public Task RetiredClipDeliveryKeepsPostedNamedQueueHandoff() =>
        WithNamedQueuesAsync(async (window, model, settings, platform, library, token) =>
        {
            settings.SkipTrash = true;
            settings.DoubleClickEnabled = true;
            settings.DoubleClickAction = ClipAction.PasteAsPlainText;
            settings.QueueRemoveAfterPaste = true;
            settings.MaxHistoryItems = model.Items.Count;
            Assert.True(model.OpenNamedQueue(library.A));
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            var item = model.FilteredItems[0];
            var receipt = new TaskCompletionSource<PasteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            platform.PendingPaste = receipt;
            var pending = ClickDeferredPaste(window);
            try
            {
                await platform.PasteCompleted.WaitAsync(token);
                Assert.Single(platform.DispatchedFields);
                Assert.Equal(item.Text, Assert.Single(platform.CopiedText));
                foreach (var other in model.Items.Where(clip => !ReferenceEquals(clip, item)).ToArray())
                {
                    model.TogglePinCommand.Execute(other);
                }
                model.AddCaptured(new ClipItem
                {
                    Type = ClipItemType.Text, Text = "incoming synthetic capture", Hash = "incoming-synthetic-capture",
                    CreatedAt = item.CreatedAt.AddSeconds(1)
                });
                Assert.DoesNotContain(item, model.Items);
                receipt.SetResult(PasteResult.Posted);
                await pending.WaitAsync(token);
                Assert.Equal(library.A.ItemIds.Skip(1), (await library.ReadAAsync(token)).ItemIds);
                Assert.Equal(library.B.ItemIds, (await library.ReadBAsync(token)).ItemIds);
                Assert.Single(platform.DispatchedFields);
            }
            finally
            {
                receipt.TrySetResult(PasteResult.Rejected);
            }
        });

    /// <summary>Clicks the first visible card and retrieves the active gesture's asynchronous publication.</summary>
    private static Task ClickDeferredPaste(MainWindow window)
    {
        var card = CardAt(window, 0);
        var center = card.TranslatePoint(new Point(14, 36), window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        var deferred = typeof(MainWindow).GetField("_deferredSingleClick", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var pending = Assert.IsAssignableFrom<Task>(deferred.GetValue(window));
        Assert.False(pending.IsCompleted);
        return pending;
    }
}
