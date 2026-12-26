using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;
using ClipboardPal.Platform;
using EventType = SharpHook.Native.EventType;
using KeyCode = SharpHook.Native.KeyCode;
using ModifierMask = SharpHook.Native.ModifierMask;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Confirms each value separately using real key and pointer routes and a new destination field.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task FieldPastePanelRequiresASeparateActionForEveryField(bool remove) =>
        WithPanelAsync(FieldCards(), async (window, model, settings, platform, token) =>
        {
            settings.PermissionAccessibility = true;
            settings.QueueRemoveAfterPaste = remove;
            settings.MoveRecentToTop = true;
            var surface = await StartFieldsAsync(window, model, token);
            Assert.Equal(1, platform.LiveFieldIdentities);
            var expected = model.FilteredItems.Select(i => i.Text).ToArray();
            Assert.Equal(2, expected.Length);
            Assert.Equal(expected[0], surface.FindControl<TextBlock>("FieldValue")!.Text);
            var firstConfirm = surface.FindControl<Button>("FieldConfirm")!;
            Assert.True(firstConfirm.IsEffectivelyVisible);
            Assert.True(firstConfirm.IsEffectivelyEnabled);
            Assert.True(firstConfirm.Focusable);
            Assert.Same(firstConfirm, window.FocusManager?.GetFocusedElement());
            Assert.True(firstConfirm.IsFocused);
            platform.PressQuickSlot(1);
            window.CommitClip(model.FilteredItems[1]);
            window.CycleOrReactivate();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Empty(platform.CopiedText);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await window.PendingFieldPaste.WaitAsync(token);
            Assert.Equal(expected[0], Assert.Single(platform.CopiedText));
            Assert.Equal(1, Assert.Single(platform.DispatchedFields));
            Assert.False(window.IsPanelOnScreen);
            Assert.False(surface.IsVisible);
            Assert.Null(surface.FindControl<TextBlock>("FieldValue")!.Text);
            Assert.False(platform.HasLivePasteTarget);
            Assert.Equal(remove ? 1 : 2, model.QueueCount);

            platform.DestinationField = 42;
            window.ShowPanel();
            await SettleLayoutAsync(window);
            Assert.Equal(expected[1], surface.FindControl<TextBlock>("FieldValue")!.Text);
            Assert.Single(platform.CopiedText);
            var confirm = surface.FindControl<Button>("FieldConfirm")!;
            var center = confirm.TranslatePoint(new Point(confirm.Bounds.Width / 2, confirm.Bounds.Height / 2), window);
            Assert.NotNull(center);
            window.MouseDown(center.Value, MouseButton.Left);
            window.MouseUp(center.Value, MouseButton.Left);
            await window.PendingFieldPaste.WaitAsync(token);
            Assert.Equal(expected, platform.CopiedText);
            Assert.Equal(new[] { 1, 42 }, platform.DispatchedFields);
            Assert.Equal(model.Loc["field.complete"], platform.FeedbackCaption);
            Assert.Equal(0, platform.LiveFieldIdentities);
            Assert.False(window.IsPanelOnScreen);
            Assert.Equal(remove ? 0 : 2, model.QueueCount);
            Assert.Equal(2, model.Items.Count);
            window.ShowPanel();
            await SettleLayoutAsync(window);
            Assert.True(SearchBox(window).IsFocused);
            Assert.False(surface.IsVisible);
        });

    /// <summary>Never reveals or automatically posts the next value when a different window is activated.</summary>
    [Fact]
    public Task FieldPastePanelRejectsASecondWindowBeforeRevealingTheNextValue() =>
        WithNamedQueuesAsync(async (window, model, settings, platform, library, token) =>
        {
            settings.QueueRemoveAfterPaste = true;
            Assert.True(model.OpenNamedQueue(library.A));
            var surface = await StartFieldsAsync(window, model, token);
            Press(window, Key.Enter, PhysicalKey.Enter);
            await window.PendingFieldPaste.WaitAsync(token);
            Assert.Single(platform.CopiedText);
            Assert.Equal(library.A.ItemIds.Skip(1), (await library.ReadAAsync(token)).ItemIds);

            platform.DestinationWindow++;
            window.ShowPanel();
            await SettleLayoutAsync(window);
            Assert.Equal(model.Loc["field.changed"], surface.FindControl<TextBlock>("FieldNotice")!.Text);
            Assert.Null(surface.FindControl<TextBlock>("FieldValue")!.Text);
            Assert.Equal(0, platform.LiveFieldIdentities);
            platform.PressQuickSlot(1);
            Press(window, Key.Enter, PhysicalKey.Enter);
            await SettleLayoutAsync(window);
            Assert.False(surface.IsVisible);
            Assert.Single(platform.CopiedText);
            Assert.Single(platform.DispatchedFields);
            Assert.Equal(library.A.ItemIds.Skip(1), (await library.ReadAAsync(token)).ItemIds);
            Assert.Equal(library.B.ItemIds, (await library.ReadBAsync(token)).ItemIds);
            Assert.True(model.Items.Single(i => i.Id == library.A.ItemIds[0]).IsQueued);
        });

    /// <summary>Refuses an unverified destination before any clipboard write, including a denied permission.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task FieldPastePanelNeedsAVerifiableWindow(bool allowed) =>
        WithPanelAsync(FieldCards(), async (window, model, settings, platform, token) =>
        {
            settings.PermissionAccessibility = allowed;
            platform.CanIdentifyWindow = !allowed;
            var surface = await StartFieldsAsync(window, model, token);
            Assert.Equal(model.Loc["field.unavailable"], surface.FindControl<TextBlock>("FieldNotice")!.Text);
            Press(window, Key.Escape, PhysicalKey.Escape);
            Assert.False(surface.IsVisible);
            Assert.Equal(0, platform.LiveFieldIdentities);
            Assert.Empty(platform.CopiedText);
        });

    /// <summary>Revokes both keyboard and button confirmation after the input listener stops.</summary>
    [Fact]
    public Task FieldPastePanelStopsWhenInputTrackingIsLost() =>
        WithPanelAsync(FieldCards(), async (window, model, settings, platform, token) =>
        {
            settings.PermissionAccessibility = true;
            var surface = await StartFieldsAsync(window, model, token);
            platform.IsInstalled = false;
            Press(window, Key.Enter, PhysicalKey.Enter);
            await window.PendingFieldPaste.WaitAsync(token);
            Assert.Equal(model.Loc["field.unavailable"], surface.FindControl<TextBlock>("FieldNotice")!.Text);
            Assert.Empty(platform.CopiedText);
            Assert.Empty(platform.DispatchedFields);
            Assert.Equal(0, platform.LiveFieldIdentities);
        });

    /// <summary>Abandons an uncertain publication, rejected post or manual fallback without consuming a queue item.</summary>
    [Theory]
    [InlineData(true, 0, PasteResult.Posted, "field.failed")]
    [InlineData(false, 1, PasteResult.Posted, "field.failed")]
    [InlineData(false, 0, PasteResult.ManualPaste, "field.manual")]
    [InlineData(false, 0, PasteResult.Rejected, "field.failed")]
    public Task FieldPastePanelStopsOnAnUnconfirmedPost(bool unknown, int offset, PasteResult result, string notice) =>
        WithPanelAsync(FieldCards(), async (window, model, settings, platform, token) =>
        {
            settings.PermissionAccessibility = true;
            settings.QueueRemoveAfterPaste = true;
            platform.UnknownRevision = unknown;
            platform.RevisionOffset = offset;
            platform.DispatchResult = result;
            var surface = await StartFieldsAsync(window, model, token);
            Press(window, Key.Enter, PhysicalKey.Enter);
            await window.PendingFieldPaste.WaitAsync(token);
            Assert.Single(platform.CopiedText);
            Assert.Equal(unknown || offset != 0 ? 0 : 1, platform.DispatchedFields.Count);
            Assert.Equal(0, platform.PasteCount);
            Assert.Equal(0, platform.LiveFieldIdentities);
            if (!window.IsPanelOnScreen)
            {
                window.ShowPanel();
                await SettleLayoutAsync(window);
            }
            Assert.Equal(model.Loc[notice], surface.FindControl<TextBlock>("FieldNotice")!.Text);
            Assert.Equal(2, model.QueueCount);
        });

    /// <summary>Stops a late clipboard acknowledgement after escape and joins it during shutdown.</summary>
    [Fact]
    public Task FieldPastePanelDrainsLatePublicationWithoutDispatch() =>
        WithPanelAsync(FieldCards(), async (window, model, settings, platform, token) =>
        {
            settings.PermissionAccessibility = true;
            var surface = await StartFieldsAsync(window, model, token);
            platform.PendingText = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Press(window, Key.Enter, PhysicalKey.Enter);
            while (platform.CopiedText.Count == 0)
            {
                await Task.Delay(5, token);
            }
            var pending = window.PendingFieldPaste;
            Assert.False(pending.IsCompleted);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Press(window, Key.Escape, PhysicalKey.Escape);
            Assert.False(surface.IsVisible);
            Assert.Equal(0, platform.LiveFieldIdentities);
            var shutdown = window.StopClipActionsAsync();
            Assert.False(shutdown.IsCompleted);
            platform.PendingText.SetResult(1);
            await shutdown.WaitAsync(token);
            Assert.True(pending.IsCompletedSuccessfully);
            Assert.Single(platform.CopiedText);
            Assert.Empty(platform.DispatchedFields);
            Assert.Equal(2, model.QueueCount);
        });

    /// <summary>Revalidates the original queue definition on disk before and after the platform handoff.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public Task FieldPastePanelStopsAtExternalConflict(bool afterDispatch, bool remove) =>
        WithNamedQueuesAsync(async (window, model, settings, platform, library, token) =>
        {
            settings.QueueRemoveAfterPaste = remove;
            Assert.True(model.OpenNamedQueue(library.A));
            var surface = await StartFieldsAsync(window, model, token);
            var changed = library.A with { ItemIds = library.A.ItemIds.Reverse().ToArray() };
            if (afterDispatch)
            {
                platform.PendingPaste = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Press(window, Key.Enter, PhysicalKey.Enter);
                await platform.PasteCompleted.WaitAsync(token);
                Assert.True(platform.PendingPasteIsCurrent!());
                Assert.False(window.IsPanelOnScreen);
            }
            Assert.Equal(ClipListStatus.Success, (await library.Store.SaveAsync(library.A, changed, token)).Status);
            if (afterDispatch)
            {
                platform.PendingPaste!.SetResult(PasteResult.Posted);
            }
            else
            {
                Press(window, Key.Enter, PhysicalKey.Enter);
            }
            await window.PendingFieldPaste.WaitAsync(token);
            Assert.Equal(afterDispatch ? 1 : 0, platform.CopiedText.Count);
            Assert.Equal(afterDispatch ? 1 : 0, platform.DispatchedFields.Count);
            Assert.Equal(0, platform.LiveFieldIdentities);
            Assert.True(model.NamedQueueNeedsReload);
            Assert.Equal(changed.ItemIds, (await library.ReadAAsync(token)).ItemIds);
            if (!window.IsPanelOnScreen)
            {
                window.ShowPanel();
                await SettleLayoutAsync(window);
            }
            var notice = afterDispatch && remove ? "field.savedFailed" : "field.queueChanged";
            Assert.Equal(model.Loc[notice], surface.FindControl<TextBlock>("FieldNotice")!.Text);
            Assert.Null(surface.FindControl<TextBlock>("FieldValue")!.Text);
        });

    /// <summary>Releases a hidden session and its native window identity without requiring another panel activation.</summary>
    [Fact]
    public Task FieldPastePanelReleasesExpiredWindowIdentity() =>
        WithPanelAsync(FieldCards(), async (window, model, settings, platform, token) =>
        {
            settings.PermissionAccessibility = true;
            settings.QueueRemoveAfterPaste = false;
            var surface = await StartFieldsAsync(window, model, token);
            Press(window, Key.Enter, PhysicalKey.Enter);
            await window.PendingFieldPaste.WaitAsync(token);
            Assert.False(window.IsPanelOnScreen);
            while (platform.LiveFieldIdentities != 0)
            {
                await Task.Delay(10, token);
            }
            window.ShowPanel();
            await SettleLayoutAsync(window);
            Assert.Equal(model.Loc["field.expired"], surface.FindControl<TextBlock>("FieldNotice")!.Text);
            Assert.Null(surface.FindControl<TextBlock>("FieldValue")!.Text);
            Assert.Single(platform.CopiedText);
        }, fieldIdleTimeout: TimeSpan.FromMilliseconds(600));

    /// <summary>Retires an evicted named member even when deletion bypasses the trash during a delayed write.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task FieldPastePanelCannotPostAnEvictedNamedMember(bool clearAll) =>
        WithNamedQueuesAsync(async (window, model, settings, platform, library, token) =>
        {
            settings.SkipTrash = true;
            settings.QueueRemoveAfterPaste = true;
            Assert.True(model.OpenNamedQueue(library.B));
            var selected = model.FilteredItems[0];
            Assert.False(selected.IsQueued);
            var surface = await StartFieldsAsync(window, model, token);
            platform.PendingText = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                Press(window, Key.Enter, PhysicalKey.Enter);
                while (platform.CopiedText.Count == 0)
                {
                    await Task.Delay(5, token);
                }
                if (clearAll)
                {
                    Assert.True(await model.ClearAllHistoryAsync(token));
                }
                else
                {
                    settings.MaxHistoryItems = 2;
                }
                Assert.DoesNotContain(selected, model.Items);
                Assert.False(selected.IsInTrash);
            }
            finally
            {
                platform.PendingText.TrySetResult(1);
            }
            await window.PendingFieldPaste.WaitAsync(token);
            Assert.Empty(platform.DispatchedFields);
            Assert.Equal(0, platform.LiveFieldIdentities);
            Assert.Null(surface.FindControl<TextBlock>("FieldValue")!.Text);
            Assert.Equal(library.B.ItemIds, (await library.ReadBAsync(token)).ItemIds);
        });

    /// <summary>Waits for an irreversible post to finish without exposing the next value or abandoning a successful queue commit.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task FieldPastePanelJoinsPostedSaveBeforeReopenOrQuit(bool otherWindow, bool quit)
    {
        var cards = SampleCards(2);
        var queue = new ClipList(Guid.NewGuid(), "Synthetic queue", ClipListKind.Queue, [cards[0].Id, cards[1].Id]);
        var store = new DelayedCollectionStore(queue);
        return WithPanelAsync(cards, async (window, model, settings, platform, token) =>
        {
            settings.PermissionAccessibility = true;
            settings.QueueRemoveAfterPaste = true;
            Assert.True(model.OpenNamedQueue(queue));
            var surface = await StartFieldsAsync(window, model, token);
            Task? shutdown = null;
            try
            {
                Press(window, Key.Enter, PhysicalKey.Enter);
                await store.Started.Task.WaitAsync(token);
                Assert.False(window.IsPanelOnScreen);
                Assert.False(window.PendingFieldPaste.IsCompleted);
                if (quit)
                {
                    shutdown = window.StopClipActionsAsync();
                    Assert.False(shutdown.IsCompleted);
                    Assert.Equal(0, platform.LiveFieldIdentities);
                }
                else
                {
                    platform.DestinationField++;
                    if (otherWindow)
                    {
                        platform.DestinationWindow++;
                    }
                    window.ShowPanel();
                    await SettleLayoutAsync(window);
                    Assert.Equal(model.Loc["field.waiting"], surface.FindControl<TextBlock>("FieldNotice")!.Text);
                    Assert.Null(surface.FindControl<TextBlock>("FieldValue")!.Text);
                    Press(window, Key.Enter, PhysicalKey.Enter);
                    Assert.Single(platform.DispatchedFields);
                }
            }
            finally
            {
                store.Release.TrySetResult();
            }
            await (shutdown ?? window.PendingFieldPaste).WaitAsync(token);
            await SettleLayoutAsync(window);
            var saved = Assert.Single((await store.LoadAsync(token)).Lists);
            Assert.Equal(cards[1].Id, Assert.Single(saved.ItemIds));
            Assert.Equal(2, model.Items.Count);
            Assert.Single(platform.CopiedText);
            if (quit)
            {
                Assert.False(surface.IsVisible);
            }
            else if (otherWindow)
            {
                Assert.Equal(model.Loc["field.changed"], surface.FindControl<TextBlock>("FieldNotice")!.Text);
                Assert.Equal(0, platform.LiveFieldIdentities);
            }
            else
            {
                Assert.Equal(cards[1].Text, surface.FindControl<TextBlock>("FieldValue")!.Text);
                Assert.True(surface.FindControl<Button>("FieldConfirm")!.IsFocused);
                Press(window, Key.Escape, PhysicalKey.Escape);
                Assert.Equal(0, platform.LiveFieldIdentities);
            }
        }, collectionStore: store);
    }

    /// <summary>Uses the real hook counter with a synthetic provider, including a delayed palette Enter and a modified Enter.</summary>
    [Fact]
    public Task FieldPastePanelMatchesTheConfirmingPhysicalEnter() =>
        WithPanelAsync(FieldCards(), async (window, model, settings, platform, token) =>
        {
            using var native = new PasteHotkeyTests.NativeHook();
            await using var hook = new SharpHookHotkeyService(settings, platform, native) { PanelVisible = true };
            window.AttachHotkeys(hook);
            settings.PermissionAccessibility = true;
            var surface = await StartFieldsAsync(window, model, token);
            native.Key(EventType.KeyPressed, KeyCode.VcEnter, ModifierMask.None);
            native.Key(EventType.KeyReleased, KeyCode.VcEnter, ModifierMask.None);
            native.Key(EventType.KeyPressed, KeyCode.VcEnter, ModifierMask.LeftShift);
            Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
            native.Key(EventType.KeyReleased, KeyCode.VcEnter, ModifierMask.None);
            Assert.Empty(platform.CopiedText);
            Assert.True(surface.IsVisible);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.False(window.PendingFieldPaste.IsCompleted);
            native.Key(EventType.KeyPressed, KeyCode.VcEnter, ModifierMask.None);
            native.Key(EventType.KeyReleased, KeyCode.VcEnter, ModifierMask.None);
            await window.PendingFieldPaste.WaitAsync(token);
            Assert.Single(platform.DispatchedFields);
            Assert.False(surface.IsVisible);
            Assert.Equal(3, hook.EnterPresses);
        });

    /// <summary>Rejects repeats from a popup whose activating Enter has not yet reached the native hook.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task FieldPastePanelPopupReleaseCannotConfirmTheFirstValue(bool menuOnly) =>
        WithPanelAsync(FieldCards(), async (window, model, settings, platform, token) =>
        {
            using var native = new PasteHotkeyTests.NativeHook();
            await using var hook = new SharpHookHotkeyService(settings, platform, native) { PanelVisible = true };
            window.AttachHotkeys(hook);
            settings.PermissionAccessibility = true;
            model.Space = PanelSpace.Queue;
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            var popup = await OpenPanelMenuAsync(window, "OptionsButton");
            var menu = Assert.IsAssignableFrom<Control>(popup.Child);
            var command = Assert.Single(menu.GetVisualDescendants().OfType<MenuItem>(),
                entry => Equals(entry.Header, model.Loc["field.start"]));
            Assert.True(command.Focus());
            var root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(command));
            if (menuOnly)
            {
                // Headless uses an overlay. Deliver a handled event only to the popup listener, then
                // activate the command as a separate popup would, skipping the main window key route.
                command.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter,
                    PhysicalKey = PhysicalKey.Enter, Handled = true
                });
                command.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            }
            else
            {
                root.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            }
            await SettleLayoutAsync(window);
            var surface = window.FindControl<FieldPasteView>("FieldSurface")!;
            Assert.True(surface.IsVisible);
            native.Key(EventType.KeyPressed, KeyCode.VcEnter, ModifierMask.None);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            native.Key(EventType.KeyReleased, KeyCode.VcEnter, ModifierMask.None);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await window.PendingFieldPaste.WaitAsync(token);
            Assert.Empty(platform.CopiedText);
            Assert.True(surface.FindControl<Button>("FieldConfirm")!.IsFocused);

            native.Key(EventType.KeyPressed, KeyCode.VcEnter, ModifierMask.None);
            Press(window, Key.Enter, PhysicalKey.Enter);
            native.Key(EventType.KeyReleased, KeyCode.VcEnter, ModifierMask.None);
            await window.PendingFieldPaste.WaitAsync(token);
            Assert.Single(platform.DispatchedFields);
        });

    /// <summary>Exercises the popup route and keyboard-only scrolling before sending the full untruncated value.</summary>
    [Fact]
    public Task FieldPastePanelMenuAndKeyboardScrollPreserveTheFullPayload()
    {
        var cards = FieldCards();
        cards[0].Text = string.Concat(Enumerable.Repeat("Synthetic line\n", 180)) + "last";
        return WithPanelAsync(cards, async (window, model, settings, platform, token) =>
        {
            settings.PermissionAccessibility = true;
            settings.HidePopupOnOutsideClick = true;
            model.Space = PanelSpace.Queue;
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            var popup = await OpenPanelMenuAsync(window, "OptionsButton");
            var menu = Assert.IsAssignableFrom<Control>(popup.Child);
            var command = Assert.Single(menu.GetVisualDescendants().OfType<MenuItem>(),
                entry => Equals(entry.Header, model.Loc["field.start"]));
            Assert.True(command.IsEffectivelyEnabled);
            var invoked = 0;
            command.AddHandler(MenuItem.ClickEvent, (_, _) => invoked++, handledEventsToo: true);
            Assert.True(command.Focus());
            var root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(command));
            platform.ClickOutside();
            Press(root, Key.Enter, PhysicalKey.Enter);
            platform.ClickOutside();
            await SettleLayoutAsync(window);
            var surface = window.FindControl<FieldPasteView>("FieldSurface")!;
            Assert.Equal(1, invoked);
            Assert.False(popup.IsOpen);
            Assert.True(window.IsPanelOnScreen);
            Assert.True(surface.IsVisible);
            Assert.Empty(platform.CopiedText);
            Assert.True(surface.FindControl<TextBlock>("FieldLimit")!.IsEffectivelyVisible);
            var scroll = surface.FindControl<ScrollViewer>("FieldScroll")!;
            Press(window, Key.PageDown, PhysicalKey.PageDown);
            Assert.True(scroll.Offset.Y > 0);
            Press(window, Key.Home, PhysicalKey.Home);
            Assert.Equal(0, scroll.Offset.Y);
            Assert.Empty(platform.CopiedText);
            Press(window, Key.Space, PhysicalKey.Space);
            Assert.Empty(platform.CopiedText);
            Assert.True(surface.FindControl<Button>("FieldConfirm")!.IsFocused);
            Press(window, Key.Enter, PhysicalKey.Enter);
            await window.PendingFieldPaste.WaitAsync(token);
            Assert.Equal(cards[0].Text, Assert.Single(platform.CopiedText));
            Assert.Single(platform.DispatchedFields);
        });
    }

    /// <summary>Seeds the main queue with a stable order and no external content.</summary>
    private static ClipItem[] FieldCards()
    {
        var cards = SampleCards(2);
        for (var index = 0; index < cards.Length; index++)
        {
            cards[index].IsQueued = true;
            cards[index].QueuePosition = index + 1;
        }
        return cards;
    }

    /// <summary>Starts the session through the searchable palette without sending the activating Enter to the destination.</summary>
    private static async Task<FieldPasteView> StartFieldsAsync(MainWindow window, MainViewModel model, CancellationToken token)
    {
        if (!model.IsQueueSpace)
        {
            model.Space = PanelSpace.Queue;
        }
        await model.AwaitSearchAsync(token);
        await SettleLayoutAsync(window);
        Press(window, Key.K, PhysicalKey.K, RawInputModifiers.Control);
        window.KeyTextInput(model.Loc["field.start"]);
        Assert.Single(window.FindControl<ListBox>("PaletteResults")!.Items.Cast<object>());
        Press(window, Key.Enter, PhysicalKey.Enter);
        await SettleLayoutAsync(window);
        var surface = window.FindControl<FieldPasteView>("FieldSurface")!;
        Assert.True(surface.IsVisible);
        return surface;
    }
}
