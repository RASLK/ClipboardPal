using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class ClipCollectionsWindowTests
{
    /// <summary>Creates, edits and deletes definitions explicitly and returns a collection only when it is opened.</summary>
    [Fact]
    public Task EditsOnlyCollectionDefinitionsAndOpensTheExplicitSelection() => OnUiAsync(async (owner, token) =>
    {
        var card = Guid.NewGuid();
        var otherCard = Guid.NewGuid();
        var archive = new ClipList(Guid.NewGuid(), "Archive", ClipListKind.Collection, [otherCard]);
        var queue = new ClipList(Guid.NewGuid(), "Queue fixture", ClipListKind.Queue, [card]);
        var store = new TestStore(archive, queue);
        var localization = new LocalizationService();
        using var editor = new Editor(owner, new ClipCollectionsWindow(card, archive.Id, localization, store));
        var window = editor.Window;
        await WaitForBrowseAsync(window, token);
        var list = Find<ListBox>(window, "CollectionsList");
        Assert.Same(archive, Assert.Single(list.Items));
        Assert.Same(archive, list.SelectedItem);
        Assert.Contains(queue, window.LoadedLists!);

        Click(window, "NewButton");
        var name = Find<TextBox>(window, "CollectionName");
        var include = Find<CheckBox>(window, "IncludeCard");
        Assert.True(include.IsVisible);
        Assert.Equal(false, include.IsChecked);
        Assert.False(Find<Button>(window, "SaveButton").IsEnabled);
        name.Text = "Discard this name";
        include.IsChecked = true;
        var copying = new RoutedEventArgs(TextBox.CopyingToClipboardEvent);
        var cutting = new RoutedEventArgs(TextBox.CuttingToClipboardEvent);
        name.RaiseEvent(copying);
        name.RaiseEvent(cutting);
        Assert.True(copying.Handled);
        Assert.True(cutting.Handled);
        Click(window, "CancelEditButton");
        Assert.Equal(0, store.SaveCount);

        Click(window, "NewButton");
        Assert.Equal(false, include.IsChecked);
        name.Text = "  Project notes  ";
        include.IsChecked = true;
        Click(window, "SaveButton");
        await WaitForBrowseAsync(window, token);
        var created = Assert.IsType<ClipList>(list.SelectedItem);
        Assert.Equal("Project notes", created.Name);
        Assert.Equal(card, Assert.Single(created.ItemIds));
        Assert.Equal(ClipListKind.Collection, created.Kind);
        Assert.False(editor.Result.IsCompleted);

        var membership = Find<TextBlock>(window, "MembershipLabel");
        Assert.Equal(localization["clipList.removeSelected"], membership.Text);
        Click(window, "ToggleCardButton");
        await WaitForBrowseAsync(window, token);
        Assert.Equal(localization["clipList.add"], membership.Text);
        Assert.Empty(Assert.IsType<ClipList>(list.SelectedItem).ItemIds);
        Click(window, "ToggleCardButton");
        await WaitForBrowseAsync(window, token);
        Assert.Equal(card, Assert.Single(Assert.IsType<ClipList>(list.SelectedItem).ItemIds));

        Click(window, "RenameButton");
        Assert.False(include.IsVisible);
        Assert.False(Find<Button>(window, "SaveButton").IsEnabled);
        name.Text = "Renamed notes";
        Click(window, "SaveButton");
        await WaitForBrowseAsync(window, token);
        var renamed = Assert.IsType<ClipList>(list.SelectedItem);
        Assert.Equal(created.Id, renamed.Id);
        Assert.Equal("Renamed notes", renamed.Name);
        Assert.Equal(card, Assert.Single(renamed.ItemIds));

        Click(window, "ConfirmDeleteButton");
        Assert.Equal(0, store.DeleteCount);
        Click(window, "DeleteButton");
        Assert.Contains(renamed.Name, Find<TextBlock>(window, "DeleteQuestion").Text!);
        Assert.Equal(0, store.DeleteCount);
        KeyGesture(window, Key.Escape, PhysicalKey.Escape);
        Assert.False(Find<Border>(window, "DeletePrompt").IsVisible);
        Assert.Equal(0, store.DeleteCount);
        Click(window, "DeleteButton");
        Click(window, "ConfirmDeleteButton");
        await WaitForBrowseAsync(window, token);
        Assert.Equal(1, store.DeleteCount);
        Assert.Same(archive, Assert.Single(list.Items));
        Assert.Equal(new[] { archive, queue }, window.LoadedLists);

        Click(window, "OpenButton");
        Assert.Same(archive, await editor.Result.WaitAsync(token));
        Assert.Equal(4, store.SaveCount);
        Assert.Equal(1, store.DeleteCount);
    });

    /// <summary>Edits only named queues, keeps other definitions intact and preserves the order of surviving cards.</summary>
    [Fact]
    public Task EditsNamedQueuesWithOrderedMembershipAndKeyboardConfirmation() => OnUiAsync(async (owner, token) =>
    {
        var card = Guid.NewGuid();
        var first = Guid.NewGuid();
        var last = Guid.NewGuid();
        var collection = new ClipList(Guid.NewGuid(), "Archive", ClipListKind.Collection, [card]);
        var otherQueue = new ClipList(Guid.NewGuid(), "Other queue", ClipListKind.Queue, [card]);
        var queue = new ClipList(Guid.NewGuid(), "Existing queue", ClipListKind.Queue, [first, card, last]);
        var store = new TestStore(collection, otherQueue, queue);
        var localization = new LocalizationService();
        using var editor = new Editor(owner, new ClipCollectionsWindow(card, queue.Id, localization, store, ClipListKind.Queue));
        var window = editor.Window;
        await WaitForBrowseAsync(window, token);
        var list = Find<ListBox>(window, "CollectionsList");
        Assert.Equal(new[] { otherQueue, queue }, list.Items.Cast<ClipList>());
        Assert.Same(queue, list.SelectedItem);
        Assert.Equal(localization["clipList.queue.title"], window.Title);
        Assert.Contains(collection, window.LoadedLists!);

        var membership = Find<TextBlock>(window, "MembershipLabel");
        Assert.Equal(localization["clipList.queue.removeSelected"], membership.Text);
        Click(window, "ToggleCardButton");
        await WaitForBrowseAsync(window, token);
        Assert.Equal(new[] { first, last }, Assert.IsType<ClipList>(list.SelectedItem).ItemIds);
        Assert.Equal(localization["clipList.queue.add"], membership.Text);
        Click(window, "ToggleCardButton");
        await WaitForBrowseAsync(window, token);
        Assert.Equal(new[] { first, last, card }, Assert.IsType<ClipList>(list.SelectedItem).ItemIds);

        Click(window, "NewButton");
        var name = Find<TextBox>(window, "CollectionName");
        var include = Find<CheckBox>(window, "IncludeCard");
        Assert.True(name.IsFocused);
        Assert.True(include.IsVisible);
        Assert.Equal(false, include.IsChecked);
        KeyGesture(window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal(2, store.SaveCount);
        name.Text = "  Follow ups  ";
        include.IsChecked = true;
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Equal(2, store.SaveCount);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await WaitForBrowseAsync(window, token);
        var created = Assert.IsType<ClipList>(list.SelectedItem);
        Assert.Equal("Follow ups", created.Name);
        Assert.Equal(ClipListKind.Queue, created.Kind);
        Assert.Equal(card, Assert.Single(created.ItemIds));
        Assert.False(editor.Result.IsCompleted);

        Click(window, "RenameButton");
        name.Text = "Renamed queue";
        KeyGesture(window, Key.Enter, PhysicalKey.Enter);
        await WaitForBrowseAsync(window, token);
        var renamed = Assert.IsType<ClipList>(list.SelectedItem);
        Assert.Equal(created.Id, renamed.Id);
        Assert.Equal("Renamed queue", renamed.Name);
        Assert.Equal(card, Assert.Single(renamed.ItemIds));

        Click(window, "DeleteButton");
        Assert.Contains(renamed.Name, Find<TextBlock>(window, "DeleteQuestion").Text!);
        KeyGesture(window, Key.Escape, PhysicalKey.Escape);
        Assert.Equal(0, store.DeleteCount);
        Click(window, "DeleteButton");
        Click(window, "ConfirmDeleteButton");
        await WaitForBrowseAsync(window, token);
        var editedQueue = Assert.Single(list.Items.Cast<ClipList>(), item => item.Id == queue.Id);
        Assert.Equal(new[] { collection, otherQueue, editedQueue }, window.LoadedLists);
        Assert.Equal(4, store.SaveCount);
        Assert.Equal(1, store.DeleteCount);
        KeyGesture(window, Key.Enter, PhysicalKey.Enter);
        Assert.Same(otherQueue, await editor.Result.WaitAsync(token));
    });

    /// <summary>Shows an empty queue editor with no membership actions when only collections exist and no card was supplied.</summary>
    [Fact]
    public Task ShowsEmptyQueueLibraryWhenOnlyCollectionsExist() => OnUiAsync(async (owner, token) =>
    {
        var collection = new ClipList(Guid.NewGuid(), "Archive", ClipListKind.Collection, []);
        var store = new TestStore(collection);
        var localization = new LocalizationService();
        using var editor = new Editor(owner, new ClipCollectionsWindow(null, collection.Id, localization, store, ClipListKind.Queue));
        var window = editor.Window;
        await WaitForBrowseAsync(window, token);
        Assert.Empty(Find<ListBox>(window, "CollectionsList").Items);
        var hint = Find<TextBlock>(window, "EmptyLabel");
        Assert.True(hint.IsVisible);
        Assert.Equal(localization["clipList.queue.empty"], hint.Text);
        Assert.False(Find<Button>(window, "ToggleCardButton").IsVisible);
        Click(window, "NewButton");
        Assert.False(Find<CheckBox>(window, "IncludeCard").IsVisible);
        KeyGesture(window, Key.Escape, PhysicalKey.Escape);
        KeyGesture(window, Key.Escape, PhysicalKey.Escape);
        Assert.Null(await editor.Result.WaitAsync(token));
        Assert.Same(collection, Assert.Single(store.Lists));
        Assert.Equal(0, store.SaveCount);
    });

    /// <summary>Preserves the last good revision, requires an explicit reload and opens the refreshed revision by keyboard.</summary>
    [Theory]
    [InlineData(ClipListKind.Collection)]
    [InlineData(ClipListKind.Queue)]
    public Task PreservesGoodStateAcrossReadAndWriteFailures(ClipListKind kind) => OnUiAsync(async (owner, token) =>
    {
        var saved = new ClipList(Guid.NewGuid(), "Original", kind, []);
        var updated = saved with { Name = "Updated elsewhere", ItemIds = [Guid.NewGuid()] };
        var next = new ClipList(Guid.NewGuid(), "Another list", kind, []);
        var store = new TestStore(saved)
        {
            LoadOverride = _ => Task.FromResult(new ClipListResult(ClipListStatus.Unavailable, []))
        };
        var localization = new LocalizationService();
        using var editor = new Editor(owner, new ClipCollectionsWindow(null, saved.Id, localization, store, kind));
        var window = editor.Window;
        var status = Find<TextBlock>(window, "LibraryStatus");
        var prefix = kind == ClipListKind.Queue ? "clipList.queue." : "clipList.";
        await WaitForAsync(status, () => status.Text == localization[prefix + "loadError"], token);
        Assert.Null(window.LoadedLists);
        Assert.Equal(kind == ClipListKind.Queue, window.RequiresQueueReview);
        Assert.False(Find<Button>(window, "NewButton").IsEnabled);
        Assert.False(Find<Button>(window, "ToggleCardButton").IsVisible);

        store.LoadOverride = null;
        Click(window, "ReloadButton");
        await WaitForBrowseAsync(window, token);
        Assert.Same(saved, Assert.Single(window.LoadedLists!));
        Assert.False(window.RequiresQueueReview);
        Click(window, "RenameButton");
        var name = Find<TextBox>(window, "CollectionName");
        name.Text = "Unsaved revision";
        store.SaveOverride = (_, _, _) => throw new IOException("Synthetic storage failure");
        Click(window, "SaveButton");
        await WaitForAsync(status, () => status.Text == localization[prefix + "saveError"], token);
        Assert.Equal("Unsaved revision", name.Text);
        Assert.True(Find<Button>(window, "SaveButton").IsEnabled);
        Assert.Same(saved, Assert.Single(window.LoadedLists!));
        Assert.False(window.RequiresQueueReview);

        store.SaveOverride = null;
        store.Lists = [updated, next];
        Click(window, "SaveButton");
        await WaitForAsync(status, () => status.Text == localization[prefix + "conflict"], token);
        Assert.Same(saved, Assert.Single(window.LoadedLists!));
        Assert.Equal(kind == ClipListKind.Queue, window.RequiresQueueReview);
        Assert.False(Find<Button>(window, "SaveButton").IsEnabled);
        Assert.False(Find<Button>(window, "OpenButton").IsEnabled);
        Click(window, "SaveButton");
        Assert.Equal(2, store.SaveCount);

        store.LoadOverride = _ => Task.FromResult(new ClipListResult(ClipListStatus.Unavailable, []));
        Click(window, "ReloadButton");
        await WaitForAsync(status, () => status.Text == localization[prefix + "loadError"], token);
        Assert.Same(saved, Assert.Single(window.LoadedLists!));
        Assert.Equal(kind == ClipListKind.Queue, window.RequiresQueueReview);

        store.LoadOverride = null;
        Click(window, "ReloadButton");
        await WaitForBrowseAsync(window, token);
        Dispatcher.UIThread.RunJobs();
        var list = Find<ListBox>(window, "CollectionsList");
        Assert.Same(updated, list.SelectedItem);
        Assert.Equal(new[] { updated, next }, window.LoadedLists);
        Assert.False(window.RequiresQueueReview);
        Assert.True(list.IsFocused || list.IsKeyboardFocusWithin);
        KeyGesture(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Same(next, list.SelectedItem);
        KeyGesture(window, Key.Up, PhysicalKey.ArrowUp);
        Assert.Same(updated, list.SelectedItem);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.False(editor.Result.IsCompleted);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Same(updated, await editor.Result.WaitAsync(token));
    });

    /// <summary>Waits for a pending write to report a cancellation, a committed snapshot or a queue conflict.</summary>
    [Theory]
    [InlineData(ClipListKind.Collection, null)]
    [InlineData(ClipListKind.Collection, ClipListStatus.Success)]
    [InlineData(ClipListKind.Queue, ClipListStatus.Conflict)]
    public Task AwaitingClosePreservesTheLastConfirmedSnapshot(ClipListKind kind, ClipListStatus? outcome) => OnUiAsync(async (owner, token) =>
    {
        var card = Guid.NewGuid();
        var saved = new ClipList(Guid.NewGuid(), "Original", kind, []);
        var store = new TestStore(saved);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.SaveOverride = async (_, replacement, writeToken) =>
        {
            started.TrySetResult(writeToken);
            await release.Task.WaitAsync(token);
            if (outcome is not { } status)
            {
                writeToken.ThrowIfCancellationRequested();
                throw new InvalidOperationException("The editor did not cancel its pending write.");
            }
            return new ClipListResult(status, status == ClipListStatus.Success ? [replacement] : []);
        };

        using var editor = new Editor(owner, new ClipCollectionsWindow(card, saved.Id, new LocalizationService(), store, kind));
        var closeAttempts = new List<bool>();
        editor.Window.Closing += (_, e) => closeAttempts.Add(e.Cancel);
        try
        {
            var window = editor.Window;
            await WaitForBrowseAsync(window, token);
            Click(window, "ToggleCardButton");
            var writeToken = await started.Task.WaitAsync(token);
            Assert.False(Find<Button>(window, "OpenButton").IsEnabled);
            Assert.False(Find<Button>(window, "ToggleCardButton").IsEnabled);
            Click(window, "ToggleCardButton");
            Assert.Equal(1, store.SaveCount);
            Assert.Same(saved, Assert.Single(window.LoadedLists!));

            Click(window, "CloseButton");
            Assert.True(writeToken.IsCancellationRequested);
            Assert.False(editor.Result.IsCompleted);
            Assert.Equal(new[] { true }, closeAttempts);
            release.TrySetResult();
            Assert.Null(await editor.Result.WaitAsync(token));
            Assert.Equal(new[] { true, false }, closeAttempts);
            var last = Assert.Single(window.LoadedLists!);
            Assert.Equal(saved.Id, last.Id);
            Assert.Equal(outcome == ClipListStatus.Success ? new[] { card } : Array.Empty<Guid>(), last.ItemIds);
            Assert.Equal(outcome == ClipListStatus.Conflict, window.RequiresQueueReview);
        }
        finally
        {
            release.TrySetResult();
        }
    });

    /// <summary>Cancels a pending initial read and leaves the snapshot unknown when no read succeeded.</summary>
    [Theory]
    [InlineData(ClipListKind.Collection)]
    [InlineData(ClipListKind.Queue)]
    public Task CanCloseWhileTheLibraryIsLoading(ClipListKind kind) => OnUiAsync(async (owner, token) =>
    {
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new TestStore
        {
            LoadOverride = async readToken =>
            {
                started.TrySetResult(readToken);
                await Task.Delay(Timeout.InfiniteTimeSpan, readToken);
                return new ClipListResult(ClipListStatus.Success, []);
            }
        };
        using var editor = new Editor(owner, new ClipCollectionsWindow(null, null, new LocalizationService(), store, kind));
        var readToken = await started.Task.WaitAsync(token);
        Assert.False(Find<Button>(editor.Window, "NewButton").IsEnabled);
        Assert.True(Find<Button>(editor.Window, "CloseButton").IsEnabled);
        KeyGesture(editor.Window, Key.Escape, PhysicalKey.Escape);
        Assert.Null(await editor.Result.WaitAsync(token));
        Assert.True(readToken.IsCancellationRequested);
        Assert.Null(editor.Window.LoadedLists);
        Assert.False(editor.Window.RequiresQueueReview);
        Assert.Equal(0, store.SaveCount);
    });

    /// <summary>Exercises the localized compact dialog in both palettes and optionally exports synthetic workflow frames.</summary>
    [Theory]
    [InlineData(ClipListKind.Collection)]
    [InlineData(ClipListKind.Queue)]
    public Task LocalizedCompactEditorRendersInLightAndDark(ClipListKind kind) => OnUiAsync(async (owner, token) =>
    {
        var saved = new ClipList(Guid.NewGuid(), "Project notes", kind, []);
        var localization = new LocalizationService();
        var prefix = kind == ClipListKind.Queue ? "clipList.queue." : "clipList.";
        var output = Environment.GetEnvironmentVariable("CLIPBOARDPAL_WORKFLOW_CAPTURE_DIR");
        foreach (var language in Enum.GetValues<UiLanguage>())
        {
            localization.SetLanguage(language);
            var store = new TestStore(saved);
            var dark = language is UiLanguage.English or UiLanguage.German or UiLanguage.Japanese;
            var app = Assert.IsAssignableFrom<App>(Application.Current);
            app.ApplyTheme(dark ? ThemeKind.Dark : ThemeKind.Light);
            using var editor = new Editor(owner, new ClipCollectionsWindow(Guid.NewGuid(), saved.Id, localization, store, kind)
            {
                Width = 320,
                Height = 290,
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light
            });
            var window = editor.Window;
            await WaitForBrowseAsync(window, token);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(localization[prefix + "title"], window.Title);
            Assert.DoesNotContain("clipList.", window.Title!);
            Assert.Equal(localization[prefix + "add"], Find<TextBlock>(window, "MembershipLabel").Text);
            Assert.Equal(localization["clipList.rename"], AutomationProperties.GetName(Find<Button>(window, "RenameButton")));
            Assert.Equal(localization[prefix + "delete"], ToolTip.GetTip(Find<Button>(window, "DeleteButton")));
            AssertInsideViewports(window, "LibraryLabel", "NewButton", "NewLabel", "OpenButton", "ToggleCardButton", "MembershipLabel",
                "RenameButton", "DeleteButton", "CloseButton");
            if (kind == ClipListKind.Collection && !string.IsNullOrEmpty(output) && language is (UiLanguage.English or UiLanguage.Russian))
            {
                SaveFrame(window, output, dark ? "collections-dark.en.png" : "collections-light.ru.png");
            }

            Click(window, "NewButton");
            Dispatcher.UIThread.RunJobs();
            Assert.True(Find<TextBox>(window, "CollectionName").IsFocused);
            AssertInsideViewports(window, "NameHeading", "CollectionName", "IncludeCardLabel", "SaveButton", "CancelEditButton");
            KeyGesture(window, Key.Escape, PhysicalKey.Escape);
            Assert.True(Find<ListBox>(window, "CollectionsList").IsFocused);

            Click(window, "RenameButton");
            Dispatcher.UIThread.RunJobs();
            AssertInsideViewports(window, "NameHeading", "CollectionName", "SaveButton", "CancelEditButton");
            Click(window, "CancelEditButton");

            Click(window, "DeleteButton");
            Dispatcher.UIThread.RunJobs();
            Assert.True(Find<Button>(window, "CancelDeleteButton").IsFocused);
            AssertInsideViewports(window, "DeleteHeading", "DeleteQuestion", "CancelDeleteButton", "ConfirmDeleteButton");
            KeyGesture(window, Key.Escape, PhysicalKey.Escape);
            Click(window, "CloseButton");
            Assert.Null(await editor.Result.WaitAsync(token));
            Assert.Equal(0, store.SaveCount);
            Assert.Equal(0, store.DeleteCount);
        }

        localization.SetLanguage(UiLanguage.Russian);
        Assert.IsAssignableFrom<App>(Application.Current).ApplyTheme(ThemeKind.Light);
        var sampleNames = new[] { "План на неделю", "Письма клиентам", "Материалы к встрече", "Заметки по проекту", "Частые ответы" };
        var samples = sampleNames.Select(name => new ClipList(Guid.NewGuid(), name, kind, [])).ToArray();
        using var regular = new Editor(owner, new ClipCollectionsWindow(Guid.NewGuid(), samples[1].Id, localization, new TestStore(samples), kind)
        {
            RequestedThemeVariant = ThemeVariant.Light
        });
        await WaitForBrowseAsync(regular.Window, token);
        Dispatcher.UIThread.RunJobs();
        AssertInsideViewports(regular.Window, "NewButton", "OpenButton", "ToggleCardButton", "RenameButton", "DeleteButton", "CloseButton");
        if (kind == ClipListKind.Collection && !string.IsNullOrEmpty(output))
        {
            SaveFrame(regular.Window, output, "collections-default.ru.png");
        }
    });

    /// <summary>Checks the full hit area against every clipping ancestor, including nested scroll presenters.</summary>
    private static void AssertInsideViewports(Window window, params string[] controlNames)
    {
        foreach (var name in controlNames)
        {
            var control = Assert.IsAssignableFrom<Control>(window.FindControl<Control>(name));
            Assert.True(control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0, name);
            foreach (var viewport in control.GetVisualAncestors().Where(visual => visual.ClipToBounds || visual is Window or ScrollContentPresenter))
            {
                var origin = control.TranslatePoint(default, viewport);
                Assert.NotNull(origin);
                var actual = new Rect(origin.Value, control.Bounds.Size);
                var visible = new Rect(viewport.Bounds.Size).Inflate(1);
                Assert.True(visible.Contains(actual), $"{name} extends beyond {viewport.GetType().Name}: {actual} vs {visible}");
            }
        }
    }

    /// <summary>Exports a frame of the real editor with synthetic fixtures.</summary>
    private static void SaveFrame(Window window, string output, string fileName)
    {
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(output, fileName));
    }

    /// <summary>Runs each case against the application styles in its own headless session.</summary>
    private static async Task OnUiAsync(Func<Window, CancellationToken, Task> action)
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await session.Dispatch<bool>(async () =>
        {
            var owner = new Window { Width = 360, Height = 290 };
            owner.Show();
            try
            {
                await action(owner, timeout.Token);
                return true;
            }
            finally
            {
                owner.Close();
            }
        }, timeout.Token);
    }

    /// <summary>Waits for a successful initial read or write to restore browsing.</summary>
    private static Task WaitForBrowseAsync(Window window, CancellationToken token)
    {
        var button = Find<Button>(window, "NewButton");
        return WaitForAsync(button, () => button.IsEnabled, token);
    }

    /// <summary>Observes the real control state without polling or delaying the headless dispatcher.</summary>
    private static async Task WaitForAsync(Control control, Func<bool> ready, CancellationToken token)
    {
        if (ready())
        {
            return;
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<AvaloniaPropertyChangedEventArgs> changed = (_, _) =>
        {
            if (ready())
            {
                completion.TrySetResult();
            }
        };
        control.PropertyChanged += changed;
        try
        {
            await completion.Task.WaitAsync(token);
        }
        finally
        {
            control.PropertyChanged -= changed;
        }
    }

    /// <summary>Finds the production control by its XAML name.</summary>
    private static T Find<T>(Window window, string name) where T : Control => Assert.IsType<T>(window.FindControl<T>(name));

    /// <summary>Raises the same event as an explicit button invocation.</summary>
    private static void Click(Window window, string name) => Find<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>Sends a complete key gesture within the headless window.</summary>
    private static void KeyGesture(Window window, Key key, PhysicalKey physicalKey)
    {
        window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
    }

    /// <summary>Shows an editor as a real modal child of the synthetic owner.</summary>
    private sealed class Editor(Window owner, ClipCollectionsWindow window) : IDisposable
    {
        public ClipCollectionsWindow Window { get; } = window;
        public Task<ClipList?> Result { get; } = window.ShowDialog<ClipList?>(owner);

        /// <summary>Closes an editor left open by an assertion.</summary>
        public void Dispose()
        {
            if (Window.IsVisible)
            {
                Window.Close();
            }
        }
    }

    /// <summary>Models optimistic revisions and can pause a synthetic write without a file or live profile.</summary>
    private sealed class TestStore(params ClipList[] initial) : IClipListStore
    {
        public IReadOnlyList<ClipList> Lists { get; set; } = initial;
        public Func<CancellationToken, Task<ClipListResult>>? LoadOverride { get; set; }
        public Func<ClipList?, ClipList, CancellationToken, Task<ClipListResult>>? SaveOverride { get; set; }
        public int SaveCount { get; private set; }
        public int DeleteCount { get; private set; }

        /// <inheritdoc />
        public Task<ClipListResult> LoadAsync(CancellationToken cancellationToken = default) =>
            LoadOverride?.Invoke(cancellationToken) ?? Task.FromResult(new ClipListResult(ClipListStatus.Success, Lists));

        /// <inheritdoc />
        public Task<ClipListResult> SaveAsync(ClipList? expected, ClipList replacement, CancellationToken cancellationToken = default)
        {
            SaveCount++;
            if (SaveOverride is { } save)
            {
                return save(expected, replacement, cancellationToken);
            }
            var current = Lists.FirstOrDefault(list => list.Id == replacement.Id);
            if (current != expected)
            {
                return Task.FromResult(new ClipListResult(ClipListStatus.Conflict, []));
            }
            Lists = current is null ? [.. Lists, replacement] : Lists.Select(list => list.Id == current.Id ? replacement : list).ToArray();
            return Task.FromResult(new ClipListResult(ClipListStatus.Success, Lists));
        }

        /// <inheritdoc />
        public Task<ClipListResult> DeleteAsync(ClipList expected, CancellationToken cancellationToken = default)
        {
            DeleteCount++;
            Lists = Lists.Where(list => list.Id != expected.Id).ToArray();
            return Task.FromResult(new ClipListResult(ClipListStatus.Success, Lists));
        }
    }
}
