using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.ViewModels;
using ClipboardPal.Platform;

namespace ClipboardPal;

internal partial class MainWindow
{
    private enum ClipDispatch { Rejected, Handled, Next, Complete, QueueChanged, Manual, SaveFailed }

    /// <summary>A native post may succeed while the following queue update fails.</summary>
    private readonly record struct ClipActionOutcome(ClipDispatch Status, FieldPasteStep? Next = null);

    private FieldPasteStep? _fieldStep;
    private IPasteWindowIdentity? _fieldWindow;
    private string? _fieldNotice;
    private IDisposable? _fieldTimeout;
    private long _fieldDeadline;
    private PhysicalKey _armedFieldEnter;
    private bool _fieldSending;
    internal Task PendingFieldPaste { get; private set; } = Task.CompletedTask;
    internal TimeSpan FieldPasteIdleTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Routes both pointer and accessibility actions through the same single-flight confirmation.</summary>
    private void InitializeFieldPaste()
    {
        FieldSurface.FindControl<Button>("FieldConfirm")!.Click += FieldConfirm_Click;
        FieldSurface.FindControl<Button>("FieldCancel")!.Click += FieldCancel_Click;
    }

    /// <summary>Freezes the displayed order and borrows only a window identity for the next activation.</summary>
    private void StartFieldPaste()
    {
        _clipActions.Cancel();
        _searchSession++;
        _viewModel.QuickModeReset();
        ClearCombination();
        ResetCardPress();
        var step = _viewModel.BeginFieldPaste();
        if (step is null)
        {
            EndFieldPaste("field.ineligible");
            return;
        }
        var window = CanConfirmFieldTarget ? PasteWindowIdentity.Capture(_pasteTarget) : null;
        if (window is null)
        {
            EndFieldPaste("field.unavailable");
            return;
        }

        if (_hotkeys is SharpHookHotkeyService hook)
        {
            // The palette Enter can already be counted locally while the native hook is catching up.
            _localEnter = Math.Max(_localEnter, hook.EnterPresses);
        }
        _fieldWindow = window;
        _fieldStep = step;
        ResetFieldDeadline();
        ShowFieldSurface();
    }

    /// <summary>Bounds retention of field values and native references even if the panel is never reopened.</summary>
    private void ResetFieldDeadline()
    {
        _fieldTimeout?.Dispose();
        _fieldDeadline = Environment.TickCount64 + (long)FieldPasteIdleTimeout.TotalMilliseconds;
        _fieldTimeout = DispatcherTimer.RunOnce(() =>
        {
            _fieldTimeout = null;
            if (!_fieldSending && _fieldStep is not null)
            {
                EndFieldPaste("field.expired");
            }
        }, FieldPasteIdleTimeout, DispatcherPriority.Background);
    }

    // The target stored by the session is just the window. Only a fresh activation supplies the destination field.
    private bool CanConfirmFieldTarget => _settings.PermissionAccessibility &&
        _pasteTarget is not WindowsPasteTarget { HasVerifiedFocus: false } &&
        _hotkeys is { IsInstalled: true };

    /// <summary>Refuses another window in the same process, a changed queue or a stale preview after sleep.</summary>
    private string? InvalidFieldReason(FieldPasteStep step)
    {
        if (Environment.TickCount64 >= _fieldDeadline)
        {
            return "field.expired";
        }
        if (!CanConfirmFieldTarget)
        {
            return "field.unavailable";
        }
        if (_fieldWindow?.Matches(_pasteTarget) != true)
        {
            return "field.changed";
        }
        return _viewModel.IsFieldCurrent(step) ? null : "field.queueChanged";
    }

    /// <summary>Revalidates the new foreground capture before revealing any previous field value.</summary>
    private void ResumeFieldPaste()
    {
        if (_fieldSending && _fieldStep is not null)
        {
            // Opening the panel while the previous post is acknowledged must reveal neither value.
            FieldSurface.IsVisible = true;
            FieldSurface.ShowNotice(_l10n, _l10n["field.waiting"]);
            HistorySurface.IsVisible = false;
        }
        else if (_fieldStep is { } step && InvalidFieldReason(step) is { } reason)
        {
            EndFieldPaste(reason);
        }
        else if (_fieldStep is not null || _fieldNotice is not null)
        {
            ShowFieldSurface();
        }
    }

    /// <summary>Removes the regular panel from focus navigation while field confirmation owns the window.</summary>
    private void ShowFieldSurface()
    {
        _armedFieldEnter = PhysicalKey.None;
        FieldSurface.IsVisible = true;
        if (_fieldNotice is not null)
        {
            FieldSurface.ShowNotice(_l10n, _l10n[_fieldNotice]);
        }
        else if (_fieldStep is { } step)
        {
            FieldSurface.ShowStep(_l10n, step.Number, step.Total, _viewModel.QueueTitle, step.Text, _fieldSending);
        }
        if (!_fieldSending)
        {
            FocusFieldAction();
        }
        // Move focus out of the history before hiding the subtree that hosted the palette.
        HistorySurface.IsVisible = false;
    }

    /// <summary>Starts keyboard confirmation only after the activating shortcut has been observed.</summary>
    private void FocusFieldAction()
    {
        var button = FieldSurface.FindControl<Button>(_fieldNotice is null && !_fieldSending ? "FieldConfirm" : "FieldCancel")!;
        button.Focus();
        // Avalonia can finish propagating visibility after the activating input route has returned.
        var session = _searchSession;
        Dispatcher.UIThread.Post(() =>
        {
            if (session == _searchSession && IsPanelOnScreen && IsActive && FieldSurface.IsVisible &&
                !_fieldSending && !FieldSurface.IsKeyboardFocusWithin && button.IsEffectivelyVisible && button.IsEffectivelyEnabled)
            {
                button.Focus();
            }
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Clears the preview while hidden without retaining a second copy in the visual tree.</summary>
    private void HideFieldSurface()
    {
        _armedFieldEnter = PhysicalKey.None;
        FieldSurface.Clear();
        FieldSurface.IsVisible = false;
        HistorySurface.IsVisible = true;
    }

    /// <summary>Disposes the native identity exactly once and never replays an uncertain post.</summary>
    private void EndFieldPaste(string? notice = null)
    {
        _fieldTimeout?.Dispose();
        _fieldTimeout = null;
        _fieldWindow?.Dispose();
        _fieldWindow = null;
        _fieldStep = null;
        _fieldNotice = notice;
        if (notice is not null && IsPanelOnScreen)
        {
            ShowFieldSurface();
        }
        else
        {
            HideFieldSurface();
        }
    }

    /// <summary>Abandons a preview or acknowledges a stopped session without changing the clipboard.</summary>
    private void FieldCancel_Click(object? sender, RoutedEventArgs e) => CloseFieldPaste();

    /// <summary>Returns focus to the queue and disarms any action waiting for a receipt.</summary>
    private void CloseFieldPaste()
    {
        _searchSession++;
        _clipActions.Cancel();
        EndFieldPaste();
        SearchBox.Focus();
    }

    /// <summary>Confirms a click or an accessibility invocation with a freshly captured input sequence.</summary>
    private void FieldConfirm_Click(object? sender, RoutedEventArgs e) => RequestFieldConfirmation(fromEnter: false);

    /// <summary>Keeps shutdown joined to the original dispatch even when another click arrives.</summary>
    private void RequestFieldConfirmation(bool fromEnter)
    {
        if (!_fieldSending && PendingFieldPaste.IsCompleted)
        {
            PendingFieldPaste = ConfirmFieldAsync(fromEnter);
        }
    }

    /// <summary>Counts a popup activation once even when both the popup and panel receive its key event.</summary>
    private void FieldMenu_KeyDown(object? sender, KeyEventArgs e)
    {
        var enter = PhysicalEnter(e);
        if (enter != PhysicalKey.None && _heldEnterKeys.Add(enter))
        {
            _localEnter++;
        }
    }

    /// <summary>Arms an Enter press only inside the active preview. Holding the key cannot send a second value.</summary>
    private void HandleFieldKey(KeyEventArgs e, PhysicalKey enter, bool firstEnter)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseFieldPaste();
            return;
        }
        if (enter != PhysicalKey.None)
        {
            e.Handled = true;
            if (firstEnter)
            {
                _armedFieldEnter = PhysicalKey.None;
            }
            if (firstEnter && e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None &&
                !_fieldSending && _fieldStep is not null && FieldSurface.FindControl<Button>("FieldConfirm")!.IsFocused)
            {
                _armedFieldEnter = enter;
            }
            else if (firstEnter && !_fieldSending && FieldSurface.FindControl<Button>("FieldCancel")!.IsFocused)
            {
                CloseFieldPaste();
            }
            return;
        }
        _armedFieldEnter = PhysicalKey.None;
        // A button must not interpret a held Space from another window as a fresh field confirmation.
        if (e.Key == Key.Space && FieldSurface.FindControl<Button>("FieldConfirm")!.IsFocused ||
            e.KeyModifiers == KeyModifiers.None && FieldSurface.ScrollPreview(e.Key))
        {
            e.Handled = true;
        }
    }

    /// <summary>Consumes a single physical release. The Enter used to open the palette cannot confirm its result.</summary>
    private void ReleaseFieldEnter(PhysicalKey enter, KeyEventArgs e)
    {
        if (e.Key == Key.Space && FieldSurface.FindControl<Button>("FieldConfirm")!.IsFocused)
        {
            e.Handled = true;
            return;
        }
        if (enter == PhysicalKey.None || _armedFieldEnter != enter)
        {
            return;
        }
        _armedFieldEnter = PhysicalKey.None;
        e.Handled = true;
        if (e.KeyModifiers == KeyModifiers.None && FieldSurface.FindControl<Button>("FieldConfirm")!.IsFocused)
        {
            RequestFieldConfirmation(fromEnter: true);
        }
    }

    /// <summary>Waits for the local search and native key receipt, then dispatches the exact text shown in the preview.</summary>
    private async Task ConfirmFieldAsync(bool fromEnter)
    {
        if (_fieldStep is not { } step || _fieldSending || !IsPanelOnScreen || !IsActive ||
            !FieldSurface.IsVisible || _clipActionsStopped)
        {
            return;
        }
        if (InvalidFieldReason(step) is { } reason)
        {
            EndFieldPaste(reason);
            return;
        }

        var session = _searchSession;
        var ordinal = _localEnter;
        long? receipt = _hotkeys?.InputSequence;
        _fieldSending = true;
        _fieldTimeout?.Dispose();
        _fieldTimeout = null;
        ShowFieldSurface();
        ClipActionOutcome result = default;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
            await _viewModel.AwaitSearchAsync(deadline.Token);
            if (fromEnter && _hotkeys is SharpHookHotkeyService { IsInstalled: true } hook)
            {
                receipt = await hook.GetEnterReceiptAsync(ordinal, deadline.Token);
            }
            if (ReferenceEquals(_fieldStep, step) && session == _searchSession && IsPanelOnScreen && IsActive &&
                (_hotkeys is null || receipt.HasValue) && InvalidFieldReason(step) is null)
            {
                result = await ApplyClipActionAsync(step.Item, ClipAction.PasteAsPlainText,
                    fromKeyboardTrigger: true, enterReceipt: receipt, textOnly: step.Text, field: step);
            }
        }
        catch (OperationCanceledException)
        {
            // A timeout or a revoked request has no authority to advance to the next value.
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Field confirmation failed: {exception.GetType().Name}");
        }
        finally
        {
            _fieldSending = false;
        }
        if (!ReferenceEquals(_fieldStep, step) || _clipActionsStopped)
        {
            return;
        }

        if (result is { Status: ClipDispatch.Next, Next: { } next })
        {
            _fieldStep = next;
            ResetFieldDeadline();
            if (IsPanelOnScreen)
            {
                ResumeFieldPaste();
            }
            return;
        }
        if (result.Status == ClipDispatch.Complete)
        {
            EndFieldPaste(IsPanelOnScreen ? "field.complete" : null);
            if (!IsPanelOnScreen)
            {
                _feedback.Flash(FeedbackKind.Success, caption: _l10n["field.complete"]);
            }
            return;
        }

        var message = result.Status switch
        {
            ClipDispatch.QueueChanged => "field.queueChanged",
            ClipDispatch.Manual => "field.manual",
            ClipDispatch.SaveFailed => "field.savedFailed",
            _ => "field.failed"
        };
        EndFieldPaste(message);
        if (!IsPanelOnScreen)
        {
            _feedback.Flash(FeedbackKind.Failure, caption: _l10n[message]);
        }
    }

    /// <summary>Requires a native revision or the original X11 transfer, generation and selection owner.</summary>
    private bool HasCurrentFieldReceipt(IPasteTarget? target, long revision, X11FieldReceipt? selection) =>
        target is X11PasteTarget x11
            ? x11.ClipboardOwner != 0 && selection?.IsCurrent() == true
            : PasteDispatch.MatchesClipboardRevision(revision, ReadClipboardRevision, requireReceipt: true);

    /// <summary>Commits the post separately from UI cancellation. A write failure never becomes an automatic retry.</summary>
    private async Task<ClipActionOutcome> CompletePostedFieldAsync(FieldPasteStep step)
    {
        try
        {
            _viewModel.MarkUsed(step.Item);
            var (status, next) = await _viewModel.CommitPostedFieldAsync(step, CollectionStore);
            return status switch
            {
                FieldPasteStatus.Next => new(ClipDispatch.Next, next),
                FieldPasteStatus.Complete => new(ClipDispatch.Complete),
                FieldPasteStatus.Changed => new(ClipDispatch.QueueChanged),
                _ => new(ClipDispatch.SaveFailed)
            };
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Field commit failed: {exception.GetType().Name}");
            return new(ClipDispatch.SaveFailed);
        }
    }
}
