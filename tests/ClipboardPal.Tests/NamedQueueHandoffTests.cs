using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Keeps the editor unloaded until a posted paste has removed its membership.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task NamedQueueEditorWaitsForPasteReceiptAndMembershipCommit(bool reopenQueue)
    {
        var cards = SampleCards(2);
        var queue = new ClipList(Guid.NewGuid(), "A", ClipListKind.Queue, [cards[0].Id, cards[1].Id]);
        var store = new DelayedCollectionStore(queue);
        return WithPanelAsync(cards, async (window, model, settings, platform, token) =>
        {
            settings.PermissionAccessibility = true;
            settings.QueueRemoveAfterPaste = true;
            settings.HidePopupAfterPaste = false;
            var receipt = new TaskCompletionSource<PasteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            platform.PendingPaste = receipt;
            Task? editorClosed = null;
            try
            {
                Assert.True(model.OpenNamedQueue(queue));
                model.SelectIndex(0);
                Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
                await platform.PasteCompleted.WaitAsync(token);
                var isCurrent = Assert.IsType<Func<bool>>(platform.PendingPasteIsCurrent);
                Assert.True(isCurrent());

                editorClosed = window.OpenNamedQueuesAsync();
                Assert.False(isCurrent());
                var editor = Assert.IsType<ClipCollectionsWindow>(window.LibraryWindow);
                var open = editor.FindControl<Button>("OpenButton")!;
                await SettleLayoutAsync(editor);
                Assert.Equal(0, store.Reads);
                Assert.Null(editor.LoadedLists);
                Assert.False(open.IsEnabled);

                receipt.SetResult(PasteResult.Posted);
                await store.Started.Task.WaitAsync(token);
                await SettleLayoutAsync(editor);
                Assert.Equal(0, store.Reads);
                Assert.Null(editor.LoadedLists);
                Assert.False(open.IsEnabled);

                store.Release.SetResult();
                await WaitForCollectionControlAsync(open, token);
                var loaded = Assert.Single(editor.LoadedLists!);
                Assert.Equal(queue.Id, loaded.Id);
                Assert.Equal(cards[1].Id, Assert.Single(loaded.ItemIds));
                if (reopenQueue)
                {
                    open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else
                {
                    editor.Close();
                }
                await editorClosed.WaitAsync(token);
                await model.AwaitSearchAsync(token);
                Assert.Equal(queue.Id, model.NamedQueue?.Id);
                Assert.Equal(cards[1].Id, Assert.Single(model.FilteredItems).Id);
                Assert.Equal(2, model.Items.Count);
                Assert.Single(platform.CopiedText);
            }
            finally
            {
                receipt.TrySetResult(PasteResult.Rejected);
                store.Release.TrySetResult();
                window.LibraryWindow?.Close();
                if (editorClosed is not null)
                {
                    await editorClosed.WaitAsync(token);
                }
            }
        }, collectionStore: store);
    }

    /// <summary>Drains the pending receipt before shutdown completes and rejects further clipboard actions.</summary>
    [Theory]
    [InlineData(PasteResult.Posted)]
    [InlineData(PasteResult.Rejected)]
    public Task StoppingNamedQueuePasteWaitsForReceiptAndClosesAdmission(PasteResult result) =>
        WithNamedQueuesAsync(async (window, model, settings, platform, library, token) =>
        {
            settings.QueueRemoveAfterPaste = true;
            settings.HidePopupAfterPaste = false;
            var receipt = new TaskCompletionSource<PasteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            platform.PendingPaste = receipt;
            try
            {
                Assert.True(model.OpenNamedQueue(library.A));
                var shared = model.FilteredItems[0];
                model.SelectItem(shared);
                Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
                await platform.PasteCompleted.WaitAsync(token);
                var isCurrent = Assert.IsType<Func<bool>>(platform.PendingPasteIsCurrent);
                Assert.True(isCurrent());

                var stopping = window.StopClipActionsAsync();
                Assert.False(stopping.IsCompleted);
                Assert.False(isCurrent());
                Assert.True(platform.PasteToken.IsCancellationRequested);
                Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
                await SettleLayoutAsync(window);
                Assert.Single(platform.CopiedText);
                Assert.False(stopping.IsCompleted);

                receipt.SetResult(result);
                await stopping.WaitAsync(token);
                await model.AwaitSearchAsync(token);
                var expected = result == PasteResult.Posted ? library.A.ItemIds.Skip(1) : library.A.ItemIds;
                Assert.Equal(expected, model.FilteredItems.Select(item => item.Id));
                Assert.Equal(expected, (await library.ReadAAsync(token)).ItemIds);
                Assert.Equal(library.B.ItemIds, (await library.ReadBAsync(token)).ItemIds);
                Assert.True(shared.IsQueued);

                platform.PendingPaste = null;
                model.SelectIndex(0);
                Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
                await SettleLayoutAsync(window);
                Assert.Single(platform.CopiedText);
                Assert.Equal(0, platform.PasteCount);
            }
            finally
            {
                receipt.TrySetResult(PasteResult.Rejected);
                await window.StopClipActionsAsync().WaitAsync(token);
            }
        });

    /// <summary>Rejects a paste while another list is saving and allows a new explicit action after it settles.</summary>
    [Fact]
    public Task NamedQueuePasteMustBeRetriedExplicitlyAfterCollectionRemoval() =>
        WithNamedQueuesAsync(async (window, model, settings, platform, library, token) =>
        {
            settings.QueueRemoveAfterPaste = true;
            settings.HidePopupAfterPaste = false;
            Assert.True(model.OpenNamedQueue(library.A));
            var collectionCardId = library.B.ItemIds[0];
            var collection = new ClipList(Guid.NewGuid(), "C", ClipListKind.Collection, [collectionCardId]);
            var delayed = new DelayedCollectionStore(collection);
            Assert.True(model.OpenCollection(collection));
            await model.AwaitSearchAsync(token);
            var collectionCard = Assert.Single(model.FilteredItems);
            Assert.Equal(collectionCardId, collectionCard.Id);
            var removing = model.RemoveCollectionMemberAsync(collectionCard, delayed);
            try
            {
                await delayed.Started.Task.WaitAsync(token);
                model.SetSpaceCommand.Execute(PanelSpace.Queue);
                await model.AwaitSearchAsync(token);
                Assert.Equal(library.A.Id, model.NamedQueue?.Id);
                Assert.True(model.NamedQueueBusy);
                model.SelectIndex(0);
                Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
                await SettleLayoutAsync(window);
                Assert.False(removing.IsCompleted);
                Assert.Empty(platform.CopiedText);
                Assert.False(platform.PasteCompleted.IsCompleted);
            }
            finally
            {
                delayed.Release.TrySetResult();
                await removing.WaitAsync(token);
            }

            Assert.True(await removing);
            Assert.False(model.NamedQueueBusy);
            await SettleLayoutAsync(window);
            Assert.Empty(platform.CopiedText);
            Assert.Empty(Assert.Single((await delayed.LoadAsync(token)).Lists).ItemIds);
            Assert.Equal(library.A.ItemIds, (await library.ReadAAsync(token)).ItemIds);

            Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
            await platform.PasteCompleted.WaitAsync(token);
            while (model.NamedQueueBusy)
            {
                await Task.Delay(5, token);
            }
            Assert.Equal(library.A.ItemIds.Skip(1), (await library.ReadAAsync(token)).ItemIds);
            Assert.Equal(library.B.ItemIds, (await library.ReadBAsync(token)).ItemIds);
            Assert.Contains(collectionCard, model.Items);
            Assert.Single(platform.CopiedText);
            Assert.Equal(1, platform.PasteCount);
        });
}
