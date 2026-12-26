using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Closes the saved rule editor only after its accepted change has reached the store.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task StoppingLibraryWaitsForRuleChanges(bool delete) =>
        WithPanelAsync(SampleCards(1), async (window, model, _, platform, token) =>
        {
            model.SearchText = "synthetic";
            await model.AwaitSearchAsync(token);
            var rule = new SavedSearchEntry("Sample", model.CaptureSavedSearch());
            var store = new PendingRuleStore(delete ? rule : null);
            var completion = window.OpenSavedSearchesAsync(store);
            try
            {
                var editor = ActiveCollections(window);
                var name = CollectionControl<TextBox>(editor, "RuleName");
                await WaitForCollectionControlAsync(name, token);
                if (delete)
                {
                    CollectionControl<ComboBox>(editor, "SavedChoice").SelectedIndex = 0;
                    ClickCollectionControl(editor, "DeleteButton");
                    ClickCollectionControl(editor, "ConfirmDeleteButton");
                }
                else
                {
                    name.Text = rule.Name;
                    ClickCollectionControl(editor, "SaveButton");
                }
                var writing = await store.Started.Task.WaitAsync(token);
                var stop = window.StopClipActionsAsync();
                editor.Close();
                Assert.False(writing.IsCancellationRequested);
                Assert.False(stop.IsCompleted);
                Assert.False(completion.IsCompleted);
                Assert.Same(editor, window.LibraryWindow);
                store.Release.TrySetResult();
                await stop.WaitAsync(token);
                await completion.WaitAsync(token);
                Assert.Null(window.LibraryWindow);
                Assert.Equal(delete ? null : rule, store.Entry);
                Assert.False(platform.PanelVisible);
                Assert.Empty(platform.CopiedText);
            }
            finally
            {
                store.Release.TrySetResult();
                await window.StopClipActionsAsync().WaitAsync(token);
                await completion.WaitAsync(token);
            }
        });

    /// <summary>Delays a saved search mutation before its durable result is returned.</summary>
    private sealed class PendingRuleStore(SavedSearchEntry? initial) : ISavedSearchStore
    {
        internal TaskCompletionSource<CancellationToken> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal SavedSearchEntry? Entry { get; private set; } = initial;

        /// <summary>Returns the last committed version of the synthetic library.</summary>
        public Task<SavedSearchResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SavedSearchResult(SavedSearchStatus.Success, Entry is null ? [] : [Entry]));

        /// <summary>Defers the confirmed save.</summary>
        public Task<SavedSearchResult> SaveAsync(SavedSearchEntry entry, CancellationToken cancellationToken = default) =>
            CommitAsync(entry, cancellationToken);

        /// <summary>Defers the confirmed delete.</summary>
        public Task<SavedSearchResult> DeleteAsync(SavedSearchEntry entry, CancellationToken cancellationToken = default)
        {
            Assert.Equal(Entry, entry);
            return CommitAsync(null, cancellationToken);
        }

        /// <summary>Mimics the last cancellable wait before a committed update.</summary>
        private async Task<SavedSearchResult> CommitAsync(SavedSearchEntry? replacement, CancellationToken token)
        {
            Started.TrySetResult(token);
            await Release.Task.WaitAsync(token);
            Entry = replacement;
            return await LoadAsync(token);
        }
    }

    /// <summary>Cancels a library read and keeps a late open request from reactivating the editor.</summary>
    [Fact]
    public Task StoppingLibraryCancelsLoadAndRejectsLateOpen()
    {
        var saved = new ClipList(Guid.NewGuid(), "Queue", ClipListKind.Queue, []);
        var store = new ShutdownLibraryStore(saved, pauseRead: true);
        return WithPanelAsync(SampleCards(1), async (window, model, _, platform, token) =>
        {
            var editorClosed = window.OpenNamedQueuesAsync();
            try
            {
                var readToken = await store.Started.Task.WaitAsync(token);
                var editor = Assert.IsType<ClipCollectionsWindow>(window.LibraryWindow);
                await SettleLayoutAsync(editor);
                Assert.True(editor.IsActive);
                // Headless does not deliver deactivation when another window opens.
                var deactivate = typeof(WindowBase).GetMethod("HandleDeactivated", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.NotNull(deactivate);
                deactivate.Invoke(editor, null);
                Assert.False(editor.IsActive);

                var stopped = window.StopClipActionsAsync();
                Assert.True(readToken.IsCancellationRequested);
                Assert.False(stopped.IsCompleted);
                Assert.False(editorClosed.IsCompleted);

                await window.OpenClipCollectionsAsync().WaitAsync(token);
                await SettleLayoutAsync(editor);
                Assert.False(editor.IsActive);
                Assert.False(editor.FindControl<Button>("NewButton")!.IsEnabled);
                Assert.Equal(1, store.Reads);
                Assert.Equal(0, store.Writes);

                store.Release.TrySetResult();
                await stopped.WaitAsync(token);
                Assert.True(editorClosed.IsCompletedSuccessfully);
                Assert.Null(window.LibraryWindow);
                Assert.Null(model.NamedQueue);
                Assert.False(platform.PanelVisible);
                Assert.False(SearchBox(window).IsEffectivelyEnabled);

                await window.OpenNamedQueuesAsync().WaitAsync(token);
                Assert.Null(window.LibraryWindow);
                Assert.Equal(1, store.Reads);
            }
            finally
            {
                store.Release.TrySetResult();
                await window.StopClipActionsAsync().WaitAsync(token);
                await editorClosed.WaitAsync(token);
            }
        }, collectionStore: store);
    }

    /// <summary>Lets a confirmed rename settle before shutdown without reapplying or reopening its panel scope.</summary>
    [Theory]
    [InlineData(ClipListKind.Collection)]
    [InlineData(ClipListKind.Queue)]
    public Task StoppingLibraryDrainsAConfirmedWrite(ClipListKind kind)
    {
        var cards = SampleCards(1);
        var saved = new ClipList(Guid.NewGuid(), "Original", kind, [cards[0].Id]);
        var store = new ShutdownLibraryStore(saved, pauseRead: false);
        return WithPanelAsync(cards, async (window, model, _, platform, token) =>
        {
            var isQueue = kind == ClipListKind.Queue;
            Assert.True(isQueue ? model.OpenNamedQueue(saved) : model.OpenCollection(saved));
            await model.AwaitSearchAsync(token);
            var editorClosed = isQueue ? window.OpenNamedQueuesAsync() : window.OpenClipCollectionsAsync();
            try
            {
                var editor = Assert.IsType<ClipCollectionsWindow>(window.LibraryWindow);
                var rename = editor.FindControl<Button>("RenameButton")!;
                await WaitForCollectionControlAsync(rename, token);
                rename.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                editor.FindControl<TextBox>("CollectionName")!.Text = "Committed";
                var save = editor.FindControl<Button>("SaveButton")!;
                await WaitForCollectionControlAsync(save, token);
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var writeToken = await store.Started.Task.WaitAsync(token);

                var stopped = window.StopClipActionsAsync();
                Assert.False(stopped.IsCompleted);
                Assert.False(editorClosed.IsCompleted);
                Assert.False(writeToken.IsCancellationRequested);
                Assert.False(save.IsEnabled);
                Assert.False(editor.FindControl<Button>("CloseButton")!.IsEnabled);
                Assert.Equal("Original", store.Current.Name);
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, store.Writes);

                store.Release.TrySetResult();
                await stopped.WaitAsync(token);
                Assert.True(editorClosed.IsCompletedSuccessfully);
                Assert.Null(window.LibraryWindow);
                Assert.False(platform.PanelVisible);
                await SettleLayoutAsync(window);
                Assert.False(SearchBox(window).IsFocused);
                Assert.Equal("Committed", store.Current.Name);
                Assert.Same(store.Current, Assert.Single(editor.LoadedLists!));
                Assert.Equal("Original", (isQueue ? model.NamedQueue : model.ActiveCollection)?.Name);
                Assert.Equal(1, store.Writes);
            }
            finally
            {
                store.Release.TrySetResult();
                await window.StopClipActionsAsync().WaitAsync(token);
                await editorClosed.WaitAsync(token);
            }
        }, collectionStore: store);
    }

    /// <summary>Pauses a synthetic read or write until the test observes the shutdown state.</summary>
    private sealed class ShutdownLibraryStore(ClipList initial, bool pauseRead) : IClipListStore
    {
        internal ClipList Current { get; private set; } = initial;
        internal int Reads { get; private set; }
        internal int Writes { get; private set; }
        internal TaskCompletionSource<CancellationToken> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public async Task<ClipListResult> LoadAsync(CancellationToken cancellationToken = default)
        {
            Reads++;
            if (pauseRead)
            {
                Started.TrySetResult(cancellationToken);
                await Release.Task;
                cancellationToken.ThrowIfCancellationRequested();
            }
            return new ClipListResult(ClipListStatus.Success, [Current]);
        }

        /// <inheritdoc />
        public async Task<ClipListResult> SaveAsync(ClipList? expected, ClipList replacement, CancellationToken cancellationToken = default)
        {
            Writes++;
            Started.TrySetResult(cancellationToken);
            await Release.Task.WaitAsync(cancellationToken);
            Current = replacement;
            return new ClipListResult(ClipListStatus.Success, [Current]);
        }

        /// <inheritdoc />
        public Task<ClipListResult> DeleteAsync(ClipList expected, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The shutdown case does not delete a list.");
    }
}
