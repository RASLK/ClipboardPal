using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>A dispatcher failure must release the panel fixture even when its callback cannot finish.</summary>
    [Fact]
    public async Task DispatcherFailureDoesNotPublishCardsToTheNextFixture()
    {
        using var outer = new TestHistory();
        var flushed = false;
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            WithPanelAsync(SampleCards(14), async (_, model, _, _, token) =>
            {
                Assert.Equal(14, model.Items.Count);
                var previous = await File.ReadAllBytesAsync(AppDataPaths.HistoryFile, token);
                model.ToggleQueueCommand.Execute(model.Items[0]);
                try
                {
                    Dispatcher.UIThread.Post(() => throw new InvalidOperationException("Synthetic dispatch failure."));
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, token);
                }
                finally
                {
                    // Finish the outstanding write only after the dispatcher has seen the fault.
                    await model.DisposeAsync();
                    var written = await File.ReadAllBytesAsync(AppDataPaths.HistoryFile);
                    flushed = !previous.SequenceEqual(written);
                }
            }, budget: TimeSpan.FromSeconds(25)));
        Assert.Equal("Synthetic dispatch failure.", exception.Message);
        Assert.True(flushed);
        Assert.False(File.Exists(AppDataPaths.HistoryFile));
        Assert.False(File.Exists(AppDataPaths.HistoryRecoveryFile));
        await WithPanelAsync([], (_, model, _, _, _) =>
        {
            Assert.Empty(model.Items);
            return Task.CompletedTask;
        });
    }

    /// <summary>Publishes a queue move while the start of the virtualized collection is outside the viewport.</summary>
    [Fact]
    public Task FilteredQueueMoveFromOffscreenEndRestoresTheFirstCard() =>
        WithPanelAsync(
            samples: SampleCards(60),
            test: async (window, model, _, platform, token) =>
        {
            foreach (var clip in model.Items.ToArray())
            {
                model.ToggleQueueCommand.Execute(clip);
            }
            model.Space = PanelSpace.Queue;
            model.SearchText = "synthetic";
            while (model.IsSearching)
            {
                (await platform.SearchCompletions.Reader.ReadAsync(token))();
            }
            await SettleLayoutAsync(window);
            var cards = window.GetControl<ItemsControl>("ClipsList");
            Assert.Equal(60, model.FilteredItems.Count);
            for (var turn = 0; turn < 3; turn++)
            {
                model.SelectIndex(model.FilteredItems.Count - 2);
                Press(window, Key.Down, PhysicalKey.ArrowDown);
                await SettleLayoutAsync(window);
                var selected = model.FilteredItems.Last();
                Assert.True(selected.IsSelected);
                Assert.Null(cards.ContainerFromIndex(0));
                Press(
                    window: window,
                    key: Key.Home,
                    physicalKey: PhysicalKey.Home,
                    modifiers: RawInputModifiers.Alt);
                Assert.True(model.IsSearching);
                while (model.IsSearching)
                {
                    (await platform.SearchCompletions.Reader.ReadAsync(token))();
                }
                await SettleLayoutAsync(window);
                Assert.Same(selected, model.FilteredItems[0]);
                Assert.True(selected.IsSelected);
                AssertSelectedCardVisible(window, cards, 0);
            }
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
        },
            holdSearchResults: true,
            budget: TimeSpan.FromSeconds(25));
}
