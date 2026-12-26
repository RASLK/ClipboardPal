using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class ClipTemplateInteractionTests
{
    /// <summary>Keeps edits and unresolved tokens private, persists definitions only and copies exactly the visible preview.</summary>
    [Fact]
    public async Task SavesOnlyDefinitionsAndReopensWithFreshInputs()
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var profile = new ClipTemplateTestProfile();
        await session.Dispatch(async () =>
        {
            const string body = "Hi {{who}} / {{date}} {{time}} / {{clip}}";
            const string filled = "temporary input";
            const string card = "first synthetic card";
            var writes = new List<string>();
            var clipboard = new FeedbackCaptureTests.TestClipboard { TextWrite = text =>
            {
                writes.Add(text);
                return Task.CompletedTask;
            } };
            var clock = new TestClock();
            var localization = new LocalizationService();
            var store = new ClipTemplateStore(profile.FilePath);
            var window = new ClipTemplatesWindow(card, localization, clipboard, store, clock);
            window.Show();
            try
            {
                await WaitForEditorAsync(window, timeout.Token);
                var name = Find<TextBox>(window, "TemplateName");
                var editor = Find<TextBox>(window, "TemplateBody");
                var preview = Find<TextBox>(window, "PreviewText");
                var copy = Find<Button>(window, "CopyButton");
                var save = Find<Button>(window, "SaveButton");
                Assert.Equal(localization["templates.example.body"], editor.Text);
                Assert.False(File.Exists(profile.FilePath));

                name.Text = "Sample definition";
                editor.Text = "Broken {{who";
                Assert.False(copy.IsEnabled);
                Assert.False(save.IsEnabled);
                Click(window, "CopyButton");
                Assert.Empty(writes);
                Assert.Equal("Broken {{who", editor.Text);

                editor.Text = body;
                Assert.Contains("{{who}}", preview.Text!);
                Assert.True(save.IsEnabled);
                Assert.False(copy.IsEnabled);
                var field = InputField(window);
                field.Text = filled;
                Assert.True(copy.IsEnabled);
                Assert.Equal($"Hi {filled} / 2026-12-27 01:02:03 / {card}", preview.Text);

                foreach (var editable in new[] { editor, field, preview })
                {
                    var copying = new RoutedEventArgs(TextBox.CopyingToClipboardEvent);
                    var cutting = new RoutedEventArgs(TextBox.CuttingToClipboardEvent);
                    editable.RaiseEvent(copying);
                    editable.RaiseEvent(cutting);
                    Assert.True(copying.Handled);
                    Assert.True(cutting.Handled);
                }

                Click(window, "SaveButton");
                await WaitForEditorAsync(window, timeout.Token);
                Assert.Equal(new ClipTemplateEntry("Sample definition", body), Assert.Single(store.Load().Entries));
                var raw = File.ReadAllText(profile.FilePath);
                Assert.DoesNotContain(filled, raw);
                Assert.DoesNotContain(card, raw);
                Assert.Empty(writes);

                var visible = preview.Text;
                clock.UtcNow = clock.UtcNow.AddSeconds(5);
                Click(window, "CopyButton");
                Assert.Equal(visible, Assert.Single(writes));
                Assert.False(window.IsVisible);
            }
            finally
            {
                Close(window);
            }

            var reopened = new ClipTemplatesWindow(null, localization, clipboard, new ClipTemplateStore(profile.FilePath), clock);
            reopened.Show();
            try
            {
                await WaitForEditorAsync(reopened, timeout.Token);
                Assert.Equal(body, Find<TextBox>(reopened, "TemplateBody").Text);
                Assert.True(string.IsNullOrEmpty(InputField(reopened).Text));
                InputField(reopened).Text = "changed";
                Assert.Equal(localization["templates.missingClip"], Find<TextBlock>(reopened, "PreviewMessage").Text);
                Assert.False(Find<Button>(reopened, "CopyButton").IsEnabled);
                Find<TextBox>(reopened, "TemplateBody").Text = "discarded text";
                Click(reopened, "CancelButton");
                Assert.Equal(body, Assert.Single(store.Load().Entries).Body);
                Assert.Single(writes);
            }
            finally
            {
                Close(reopened);
            }
            return true;
        }, timeout.Token);
    }

    /// <summary>Requires a second action to delete a saved template and leaves it intact after cancellation.</summary>
    [Fact]
    public async Task DeletesOnlyAfterVisibleConfirmation()
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var profile = new ClipTemplateTestProfile();
        await session.Dispatch(async () =>
        {
            var store = new ClipTemplateStore(profile.FilePath);
            var saved = new ClipTemplateEntry("Keep or delete", "sample text");
            Assert.Equal(ClipTemplateStoreStatus.Success, store.Save(saved).Status);
            var clipboard = new FeedbackCaptureTests.TestClipboard { TextWrite = _ => throw new InvalidOperationException() };
            var window = new ClipTemplatesWindow(null, new LocalizationService(), clipboard, store);
            window.Show();
            try
            {
                await WaitForEditorAsync(window, timeout.Token);
                var prompt = Find<StackPanel>(window, "DeletePrompt");
                Click(window, "ConfirmDeleteButton");
                Assert.Equal(saved, Assert.Single(store.Load().Entries));
                Click(window, "DeleteButton");
                Assert.True(prompt.IsVisible);
                Assert.Contains(saved.Name, Find<TextBlock>(window, "DeleteQuestion").Text!);
                Assert.Equal(saved, Assert.Single(store.Load().Entries));
                Click(window, "CancelDeleteButton");
                Assert.False(prompt.IsVisible);
                Assert.Equal(saved, Assert.Single(store.Load().Entries));

                Click(window, "DeleteButton");
                Click(window, "ConfirmDeleteButton");
                await WaitForEditorAsync(window, timeout.Token);
                Assert.False(prompt.IsVisible);
                Assert.Empty(new ClipTemplateStore(profile.FilePath).Load().Entries);
                Assert.True(string.IsNullOrEmpty(Find<TextBox>(window, "TemplateBody").Text));
            }
            finally
            {
                Close(window);
            }
            return true;
        }, timeout.Token);
    }

    /// <summary>Checks translated examples and the action row on the compact window in all supported languages.</summary>
    [Fact]
    public async Task LocalizedExamplesFitTheCompactEditor()
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var profile = new ClipTemplateTestProfile();
        await session.Dispatch(async () =>
        {
            var store = new ClipTemplateStore(profile.FilePath);
            var l10n = new LocalizationService();
            var titles = new HashSet<string>();
            foreach (var language in Enum.GetValues<UiLanguage>())
            {
                l10n.SetLanguage(language);
                var window = new ClipTemplatesWindow(null, l10n, new FeedbackCaptureTests.TestClipboard(), store)
                {
                    Width = 350,
                    Height = 380
                };
                Assert.True(titles.Add(window.Title!));
                window.Show();
                try
                {
                    await WaitForEditorAsync(window, timeout.Token);
                    Dispatcher.UIThread.RunJobs();
                    var field = InputField(window);
                    var copy = Find<Button>(window, "CopyButton");
                    var close = Find<Button>(window, "CancelButton");
                    Assert.Equal(l10n["templates.copy"], copy.Content);
                    Assert.False(copy.IsEnabled);
                    Assert.True(copy.Bounds.Width > 0);
                    Assert.True(copy.Bounds.Right <= ((Panel)copy.Parent!).Bounds.Width);
                    Assert.True(close.Bounds.Width > 0);
                    field.Text = "test";
                    Assert.True(copy.IsEnabled);
                    Assert.Contains("test", Find<TextBox>(window, "PreviewText").Text!);
                    Assert.Contains("sample", string.Format(CultureInfo.InvariantCulture, l10n["templates.delete.confirm"], "sample"));
                }
                finally
                {
                    Close(window);
                }
            }
            Assert.Equal(6, titles.Count);
            Assert.False(File.Exists(profile.FilePath));
            return true;
        }, timeout.Token);
    }

    /// <summary>Keeps the dispatcher responsive during storage access and closes only after the cancelled write stops.</summary>
    [Fact]
    public async Task SlowStorageKeepsEditorResponsiveAndCancelsSaveBeforeClose()
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var profile = new ClipTemplateTestProfile();
        var store = new ClipTemplateStore(profile.FilePath);
        var original = new ClipTemplateEntry("Stored template", "Original text");
        Assert.Equal(ClipTemplateStoreStatus.Success, store.Save(original).Status);
        var delayed = new DelayedStore(store, timeout.Token);
        await session.Dispatch(async () =>
        {
            var clipboard = new FeedbackCaptureTests.TestClipboard { TextWrite = _ => throw new InvalidOperationException() };
            var window = new ClipTemplatesWindow(null, new LocalizationService(), clipboard, delayed);
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => closed.TrySetResult();
            try
            {
                window.Show();
                Assert.False(await delayed.LoadStarted.Task.WaitAsync(timeout.Token));
                var editor = Find<StackPanel>(window, "LibraryEditor");
                Assert.False(editor.IsEnabled);
                Assert.True(Find<Button>(window, "CancelButton").IsEnabled);
                delayed.ReleaseLoad.TrySetResult();
                await WaitForEditorAsync(window, timeout.Token);

                var body = Find<TextBox>(window, "TemplateBody");
                body.Text = "Edited text";
                Click(window, "SaveButton");
                var (token, onDispatcher) = await delayed.SaveStarted.Task.WaitAsync(timeout.Token);
                Assert.False(onDispatcher);
                Assert.False(body.IsEffectivelyEnabled);
                Assert.False(Find<Button>(window, "CopyButton").IsEnabled);
                Click(window, "SaveButton");
                Click(window, "NewButton");
                Assert.Equal("Edited text", body.Text);

                Click(window, "CancelButton");
                Assert.True(token.IsCancellationRequested);
                Assert.False(closed.Task.IsCompleted);
                delayed.ReleaseSave.TrySetResult();
                await closed.Task.WaitAsync(timeout.Token);
                Assert.Equal(1, delayed.SaveAttempts);
                Assert.Equal(original, Assert.Single(store.Load().Entries));
            }
            finally
            {
                delayed.ReleaseLoad.TrySetResult();
                delayed.ReleaseSave.TrySetResult();
                Close(window);
            }
            return true;
        }, timeout.Token);
    }

    /// <summary>Awaits the editor's enabled state without polling or imposing a minimum wait.</summary>
    private static async Task WaitForEditorAsync(Window window, CancellationToken token)
    {
        var editor = Find<StackPanel>(window, "LibraryEditor");
        if (editor.IsEnabled)
        {
            return;
        }
        var enabled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<AvaloniaPropertyChangedEventArgs> updated = (_, _) =>
        {
            if (editor.IsEnabled)
            {
                enabled.TrySetResult();
            }
        };
        editor.PropertyChanged += updated;
        try
        {
            await enabled.Task.WaitAsync(token);
        }
        finally
        {
            editor.PropertyChanged -= updated;
        }
    }

    /// <summary>Finds the named headless control exercised by the user workflow.</summary>
    private static T Find<T>(Window window, string name) where T : Control => window.FindControl<T>(name)!;

    /// <summary>Finds the single input field generated from the current template.</summary>
    private static TextBox InputField(Window window) =>
        Assert.Single(Assert.IsType<StackPanel>(Assert.Single(Find<StackPanel>(window, "Fields").Children)).Children.OfType<TextBox>());

    /// <summary>Raises the real click handler without a native pointer or keyboard.</summary>
    private static void Click(Window window, string name) => Find<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>Closes an editor left open by a test or assertion.</summary>
    private static void Close(Window window)
    {
        if (window.IsVisible)
        {
            window.Close();
        }
    }

    /// <summary>Provides stable local date and time independent of the test host timezone.</summary>
    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 26, 22, 2, 3, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone { get; } =
            TimeZoneInfo.CreateCustomTimeZone("Template fixture", TimeSpan.FromHours(3), "Template fixture", "Template fixture");

        /// <summary>Returns the synthetic clock time for the test's current step.</summary>
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    /// <summary>Pauses real storage requests at a controlled boundary on the background worker.</summary>
    private sealed class DelayedStore(ClipTemplateStore store, CancellationToken deadline) : IClipTemplateStore
    {
        private int _saveAttempts;

        public int SaveAttempts => Volatile.Read(ref _saveAttempts);
        public TaskCompletionSource<bool> LoadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<(CancellationToken Token, bool OnDispatcher)> SaveStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseLoad { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseSave { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Holds the initial read until the test has inspected the loading controls.</summary>
        public ClipTemplateStoreResult Load(CancellationToken cancellationToken)
        {
            LoadStarted.TrySetResult(Dispatcher.UIThread.CheckAccess());
            ReleaseLoad.Task.WaitAsync(deadline).GetAwaiter().GetResult();
            return store.Load(cancellationToken);
        }

        /// <summary>Exposes whether the save was cancelled before it could touch the test library.</summary>
        public ClipTemplateStoreResult Save(ClipTemplateEntry draft, ClipTemplateEntry? original, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _saveAttempts);
            SaveStarted.TrySetResult((cancellationToken, Dispatcher.UIThread.CheckAccess()));
            ReleaseSave.Task.WaitAsync(deadline).GetAwaiter().GetResult();
            return store.Save(draft, original, cancellationToken);
        }

        /// <summary>Uses the real isolated store for any deletion.</summary>
        public ClipTemplateStoreResult Delete(ClipTemplateEntry original, CancellationToken cancellationToken) =>
            store.Delete(original, cancellationToken);
    }
}
