using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class TextActionsInteractionTests
{
    /// <summary>Keeps contextual changes local until explicit copy and makes the last tool action reversible.</summary>
    [Fact]
    public async Task SuggestionsTransformOnlyTheDraftAndUndoBeforeCopy()
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await session.Dispatch(async () =>
        {
            const string input = "https://example.test/a?utm_source=sample&item=12";
            const string clean = "https://example.test/a?item=12";
            var parts = new[] { input };
            var writes = new List<string>();
            var clipboard = new FeedbackCaptureTests.TestClipboard
            {
                TextWrite = text =>
                {
                    writes.Add(text);
                    return Task.CompletedTask;
                }
            };
            var localization = new LocalizationService();
            var window = new TextToolsWindow(parts, localization, clipboard);
            window.Show();
            try
            {
                var draft = window.FindControl<TextBox>("Editor")!;
                var suggestion = window.FindControl<Button>("SuggestedAction")!;
                var label = window.FindControl<TextBlock>("SuggestedLabel")!;
                var undo = window.FindControl<Button>("UndoActionButton")!;
                await WaitUntilAsync(() => suggestion.IsVisible, timeout.Token);
                Assert.Equal(localization["tools.action.RemoveUrlTracking"], label.Text);
                Assert.Equal(input, draft.Text);
                Assert.Empty(writes);

                Click(suggestion);
                await WaitUntilAsync(() => undo.IsEnabled, timeout.Token);
                Assert.Equal(clean, draft.Text);
                Assert.Empty(writes);
                Assert.Equal(input, parts[0]);

                Click(undo);
                Assert.Equal(input, draft.Text);
                Assert.False(undo.IsEnabled);
                draft.Text = "{\"x\":1}";
                await WaitUntilAsync(() => suggestion.IsVisible && label.Text == localization["tools.action.FormatJson"], timeout.Token);
                Click(suggestion);
                await WaitUntilAsync(() => undo.IsEnabled, timeout.Token);
                Assert.Contains('\n', draft.Text!);
                Click(window.FindControl<Button>("CancelButton")!);
                Assert.Empty(writes);
                Assert.Equal(input, parts[0]);
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.Close();
                }
            }

            var reopened = new TextToolsWindow(parts, localization, clipboard);
            reopened.Show();
            try
            {
                var suggestion = reopened.FindControl<Button>("SuggestedAction")!;
                var undo = reopened.FindControl<Button>("UndoActionButton")!;
                await WaitUntilAsync(() => suggestion.IsVisible, timeout.Token);
                Click(suggestion);
                await WaitUntilAsync(() => undo.IsEnabled, timeout.Token);
                Click(reopened.FindControl<Button>("CopyButton")!);
                Assert.Equal(clean, Assert.Single(writes));
                Assert.False(reopened.IsVisible);
                Assert.Equal(input, parts[0]);
            }
            finally
            {
                if (reopened.IsVisible)
                {
                    reopened.Close();
                }
            }
            return true;
        }, timeout.Token);
    }

    /// <summary>Shows decoded Unicode and mixed line endings in the draft and restores the original on undo.</summary>
    [Fact]
    public async Task Base64SuggestionPreservesLineEndingsAndRequiresExplicitCopy()
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await session.Dispatch<bool>(async () =>
        {
            const string text = " café\r\n日本語\nLast\r";
            var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text));
            var parts = new[] { encoded };
            var writes = new List<string>();
            var clipboard = new FeedbackCaptureTests.TestClipboard
            {
                TextWrite = value =>
                {
                    writes.Add(value);
                    return Task.CompletedTask;
                }
            };
            var localization = new LocalizationService();
            var window = new TextToolsWindow(parts, localization, clipboard);
            window.Show();
            try
            {
                var editor = window.FindControl<TextBox>("Editor")!;
                var suggestion = window.FindControl<Button>("SuggestedAction")!;
                var label = window.FindControl<TextBlock>("SuggestedLabel")!;
                var undo = window.FindControl<Button>("UndoActionButton")!;
                await WaitUntilAsync(() => suggestion.IsVisible, timeout.Token);
                Assert.Equal(localization["tools.action.DecodeBase64"], label.Text);
                Click(suggestion);
                await WaitUntilAsync(() => undo.IsEnabled, timeout.Token);
                Assert.Equal(text, editor.Text);
                Assert.Empty(writes);
                Assert.Equal(encoded, parts[0]);

                Click(undo);
                Assert.Equal(encoded, editor.Text);
                await WaitUntilAsync(() => suggestion.IsVisible, timeout.Token);
                Click(suggestion);
                await WaitUntilAsync(() => undo.IsEnabled, timeout.Token);
                Click(window.FindControl<Button>("CopyButton")!);
                Assert.Equal(text, Assert.Single(writes));
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.Close();
                }
            }
            return true;
        }, timeout.Token);
    }

    /// <summary>Keeps a decoded NUL in the draft and blocks clipboard commands that would truncate the text.</summary>
    [Fact]
    public async Task DraftWithNulCannotBeCopiedOrCut()
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await session.Dispatch<bool>(() =>
        {
            const string input = "YQBi";
            const string previousClipboard = "Existing clipboard text";
            var clipboardText = previousClipboard;
            var writes = 0;
            var clipboard = new FeedbackCaptureTests.TestClipboard
            {
                TextWrite = value =>
                {
                    clipboardText = value;
                    writes++;
                    return Task.CompletedTask;
                }
            };
            var parts = new[] { input };
            var localization = new LocalizationService();
            var window = new TextToolsWindow(parts, localization, clipboard);
            window.Show();
            try
            {
                var editor = window.FindControl<TextBox>("Editor")!;
                var copy = window.FindControl<Button>("CopyButton")!;
                var message = window.FindControl<TextBlock>("Message")!;
                Assert.True(TextActions.TryApply(input, TextAction.DecodeBase64, out var decoded));
                Assert.Equal("a\0b", decoded);
                editor.Text = decoded;

                Click(copy);
                Assert.Equal(localization["tools.copy.error.nul"], message.Text);
                Assert.True(window.IsVisible);

                editor.SelectAll();
                var copying = new RoutedEventArgs(TextBox.CopyingToClipboardEvent);
                var cutting = new RoutedEventArgs(TextBox.CuttingToClipboardEvent);
                editor.RaiseEvent(copying);
                editor.RaiseEvent(cutting);
                Assert.True(copying.Handled);
                Assert.True(cutting.Handled);
                Assert.Equal(decoded, editor.Text);
                Assert.Equal(input, Assert.Single(parts));
                Assert.Equal(previousClipboard, clipboardText);
                Assert.Equal(0, writes);

                editor.SelectionStart = 0;
                editor.SelectionEnd = 1;
                var safeSelection = new RoutedEventArgs(TextBox.CopyingToClipboardEvent);
                editor.RaiseEvent(safeSelection);
                Assert.False(safeSelection.Handled);

                editor.Text = input;
                Click(copy);
                Assert.Equal(input, clipboardText);
                Assert.Equal(1, writes);
                Assert.False(window.IsVisible);
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.Close();
                }
            }
            return true;
        }, timeout.Token);
    }

    /// <summary>Raises the real button click handler in the headless window.</summary>
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>Waits for the draft worker to publish UI state without blocking the dispatcher.</summary>
    private static async Task WaitUntilAsync(Func<bool> ready, CancellationToken cancellationToken)
    {
        while (!ready())
        {
            await Task.Delay(10, cancellationToken);
        }
    }
}
