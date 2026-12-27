using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;

namespace ClipboardPal;

/// <summary>Edits the reading order of regions on a single, already marked screenshot.</summary>
public partial class OcrRegionsView : UserControl, IAsyncDisposable
{
    private static readonly string[] Separators = ["\n", "\n\n", "\t", " "];
    private static readonly TimeSpan BatchLimit = TimeSpan.FromMinutes(1);
    private OcrReviewDraft? _draft;
    private ILocalizationService? _loc;
    private OcrRegionImage? _image;
    private OcrRegionPlan? _plan;
    private CancellationTokenSource? _lifetime;
    private CancellationTokenSource? _batch;
    private Task _worker = Task.CompletedTask;
    private bool _refreshing;

    internal event Action? BackRequested;
    internal event Action<string>? TextRequested;
    internal Bitmap? Preview => _image?.Preview;
    internal TimeProvider Clock { get; init; } = TimeProvider.System;
    private bool CanEdit => _plan is not null && _batch is null && !RegionTextPage.IsVisible &&
        _lifetime is { IsCancellationRequested: false };

    /// <summary>Connect the canvas and list to the same selection and order.</summary>
    public OcrRegionsView()
    {
        InitializeComponent();
        RegionCanvas.ZoomChanged += ShowZoom;
        RegionCanvas.RegionAdded += AddRegion;
        RegionCanvas.RegionChanged += ChangeRegion;
        RegionCanvas.RegionSelected += SelectRegion;
        RegionCanvas.RemoveRequested += RemoveCurrent;
    }

    /// <summary>Attach one private draft and prepare its source once, even when the user revisits the page.</summary>
    internal void Begin(OcrReviewDraft draft, ILocalizationService loc, bool canReturn, CancellationToken token)
    {
        if (_lifetime is not null)
        {
            throw new InvalidOperationException("The view already owns a draft.");
        }
        _draft = draft;
        _loc = loc;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        Heading.Text = Label("title");
        Guidance.Text = Label("help");
        OrderLabel.Text = Label("order");
        SeparatorLabel.Text = Label("separator");
        FitButton.Content = Label("fit");
        StopButton.Content = Label("stop");
        UseButton.Content = Label("use");
        ListHint.Text = Label("tip");
        LoadMessage.Text = Label("loading");
        Separator.ItemsSource = new[] { Label("line"), Label("paragraph"), Label("tab"), Label("space") };
        Separator.SelectedIndex = 0;
        AutomationProperties.SetName(RegionCanvas, Label("canvas"));
        AutomationProperties.SetHelpText(RegionCanvas, Label("keys"));
        AutomationProperties.SetLabeledBy(RegionsList, OrderLabel);
        AutomationProperties.SetLabeledBy(Separator, SeparatorLabel);
        Describe(AddFrameButton, "add");
        Describe(UpButton, "up");
        Describe(DownButton, "down");
        Describe(RemoveButton, "remove");
        Describe(ZoomInButton, "zoomIn");
        Describe(ZoomOutButton, "zoomOut");
        InitializeRegionTextEditing();
        UpdateBack(canReturn);
        ShowZoom();
        Refresh();
        _worker = LoadAsync(draft, _lifetime.Token);
    }

    /// <summary>Distinguish closing a new review from returning to a draft that is still available.</summary>
    internal void UpdateBack(bool canReturn)
    {
        BackButton.Content = canReturn ? Label("back") : _loc!["dialog.cancel"];
    }

    /// <summary>Cancel the most local operation first, leaving completed text in the draft.</summary>
    internal void Dismiss()
    {
        if (RegionTextPage.IsVisible)
        {
            CloseRegionTextEditor();
        }
        else if (Separator.IsDropDownOpen)
        {
            Separator.IsDropDownOpen = false;
        }
        else if (_batch is not null)
        {
            StopBatch();
        }
        else if (!RegionCanvas.CancelGesture())
        {
            BackRequested?.Invoke();
        }
    }

    /// <summary>Read pixels on a worker and never install a preview after the review has closed.</summary>
    private async Task LoadAsync(OcrReviewDraft draft, CancellationToken token)
    {
        try
        {
            _image = await Task.Run(() =>
            {
                using var input = draft.OpenImage();
                return OcrRegionImage.Open(input, token);
            }, token);
            token.ThrowIfCancellationRequested();
            _plan = new OcrRegionPlan(_image.PixelSize);
            RegionCanvas.Begin(_image.Preview, _image.PixelSize);
            LoadMessage.IsVisible = false;
            Refresh();
            if (IsEffectivelyVisible && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null)
            {
                RegionCanvas.Focus();
            }
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // Disposal joins this worker and owns any successfully decoded source.
        }
        catch (Exception)
        {
            _plan = null;
            LoadMessage.Text = Label("imageError");
            LoadMessage.IsVisible = true;
            Refresh();
        }
    }

    /// <summary>Read local strings without passing backend errors, paths or recognized text to diagnostics.</summary>
    private string Label(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, _loc!["shot.ocr.zones." + key], args);

    /// <summary>Give every icon an accessible name and a description on hover.</summary>
    private void Describe(Button button, string key)
    {
        AutomationProperties.SetName(button, Label(key));
        ToolTip.SetTip(button, Label(key));
    }

    /// <summary>Keep the moving selection independent of the stored text until the crop actually changes.</summary>
    private void ChangeRegion(int index, PixelRect bounds)
    {
        if (CanEdit && (uint)index < _plan!.Entries.Count && _plan.Entries[index].Bounds != bounds)
        {
            bool accepted = _plan.Change(index, bounds);
            Refresh(accepted ? null : Label("invalid"));
        }
    }

    /// <summary>Add at the end of the reading order, retaining the current selection on invalid input.</summary>
    private void AddRegion(PixelRect bounds)
    {
        if (!CanEdit)
        {
            return;
        }
        if (_plan!.Add(bounds))
        {
            Refresh();
        }
        else
        {
            Refresh(_plan.Entries.Count == OcrRegionPlan.Limit ? Label("limit", OcrRegionPlan.Limit) : Label("invalid"));
        }
    }

    /// <summary>Reflect selection without rebuilding the list or interrupting the pointer gesture.</summary>
    private void SelectRegion(int index)
    {
        if (_refreshing || RegionTextPage.IsVisible || _plan is null || !_plan.Select(index))
        {
            return;
        }
        _refreshing = true;
        try
        {
            RegionsList.SelectedIndex = index;
            RegionsList.ScrollIntoView(index);
            SyncCanvas();
            UpdateButtons();
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>Use the ordered indices on both surfaces, including after a deletion or move.</summary>
    private void SyncCanvas()
    {
        if (_plan is not null)
        {
            RegionCanvas.SetRegions(_plan.Entries.Select(entry => entry.Bounds).ToArray(), _plan.SelectedIndex);
        }
    }

    /// <summary>Project up to eight entries and show a bounded excerpt for each successful recognition.</summary>
    private void Refresh(string? message = null)
    {
        var keepListFocus = RegionsList.IsKeyboardFocusWithin;
        _refreshing = true;
        try
        {
            RegionsList.Items.Clear();
            if (_plan is not null)
            {
                for (int index = 0; index < _plan.Entries.Count; index++)
                {
                    RegionsList.Items.Add(CreateRow(index, _plan.Entries[index]));
                }
                RegionsList.SelectedIndex = _plan.SelectedIndex;
                if (_plan.SelectedIndex >= 0)
                {
                    RegionsList.ScrollIntoView(_plan.SelectedIndex);
                }
            }
            SyncCanvas();
            var count = _plan?.Entries.Count ?? 0;
            CountLabel.Text = Label("count", count, OcrRegionPlan.Limit);
            ListHint.IsVisible = count == 0;
            UpdateButtons();
            bool failed = _plan?.Entries.Any(entry => IsIssue(entry.Status)) == true;
            bool oversized = _plan?.Entries.Any(entry => entry.Status == OcrRegionStatus.TooLong) == true;
            StatusText.Text = message ?? (_plan is null ? null : _plan.Ready ? Label("ready") :
                oversized ? Label("reduce") : failed ? Label("partial") : Guidance.IsVisible ? Label("keys") : Label("help"));
            StatusText.Classes.Set("issue", _batch is null && (failed || message is not null));
        }
        finally
        {
            _refreshing = false;
        }
        if (keepListFocus && !RegionsList.IsKeyboardFocusWithin && RegionsList.IsEffectivelyVisible)
        {
            FocusSelectedRegion();
        }
    }

    /// <summary>Returns focus to the selected row after the list recreates its containers.</summary>
    private void FocusSelectedRegion()
    {
        if (RegionsList.SelectedIndex >= 0)
        {
            RegionsList.UpdateLayout();
            RegionsList.ContainerFromIndex(RegionsList.SelectedIndex)?.Focus();
        }
    }

    /// <summary>Represent status explicitly so an empty result cannot be mistaken for omitted text.</summary>
    private static bool IsIssue(OcrRegionStatus status) => status is OcrRegionStatus.Empty or OcrRegionStatus.Unavailable
        or OcrRegionStatus.Failed or OcrRegionStatus.TooLong;

    /// <summary>Display dimensions and a short result. The full text is assembled only on request.</summary>
    private ListBoxItem CreateRow(int index, OcrRegionEntry entry)
    {
        var label = Label("item", index + 1);
        var status = Label("status." + entry.Status);
        var size = $"{entry.Bounds.Width} × {entry.Bounds.Height}";
        var heading = new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis };
        var detail = new TextBlock();
        detail.Classes.Add("region-note");
        detail.Classes.Set("issue", IsIssue(entry.Status));
        var text = entry.Text;
        if (text is { Length: > 96 })
        {
            text = text[..(char.IsHighSurrogate(text[95]) ? 95 : 96)] + "…";
        }
        detail.Text = text?.ReplaceLineEndings(" ") ?? (IsIssue(entry.Status) ? status : $"{size} · {status}");
        var info = new StackPanel { Spacing = 2, Children = { heading, detail } };
        Grid.SetColumn(info, 1);
        var number = new TextBlock { Text = (index + 1).ToString(CultureInfo.CurrentCulture) };
        number.Classes.Add("region-index");
        var badge = new Border { Width = 25, Height = 25, CornerRadius = new CornerRadius(8),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Child = number };
        badge.Classes.Add("region-badge");
        var row = new ListBoxItem
        {
            Content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8,
                Children = { badge, info } }
        };
        row.Classes.Add("region-item");
        AutomationProperties.SetName(row, $"{label} · {size} · {status}");
        return row;
    }

    /// <summary>Expose only one primary action and never publish a partially recognized collection.</summary>
    private void UpdateButtons()
    {
        int selected = _plan?.SelectedIndex ?? -1;
        int count = _plan?.Entries.Count ?? 0;
        bool busy = _batch is not null;
        bool ready = _plan?.Ready == true;
        RegionCanvas.IsEnabled = CanEdit;
        ZoomTools.IsEnabled = CanEdit;
        Separator.IsEnabled = CanEdit;
        AddFrameButton.IsEnabled = CanEdit && count < OcrRegionPlan.Limit;
        UpButton.IsEnabled = CanEdit && selected > 0;
        DownButton.IsEnabled = CanEdit && selected >= 0 && selected + 1 < count;
        RemoveButton.IsEnabled = CanEdit && selected >= 0;
        EditTextButton.IsVisible = CanEdit && SelectedResult is not null;
        BackButton.IsEnabled = !busy;
        StopButton.IsVisible = busy;
        StopButton.IsEnabled = _batch is { IsCancellationRequested: false };
        UseButton.IsVisible = ready && !busy;
        bool runnable = CanEdit && _plan!.Entries.Any(IsRunnable);
        RecognizeButton.IsVisible = !ready && !busy && (count == 0 || runnable);
        RecognizeButton.IsEnabled = runnable;
        RecognizeButton.Content = Label(_plan?.Entries.Any(entry => IsIssue(entry.Status)) == true ? "retry" : "recognize");
    }

    /// <summary>Skip completed regions on retry. Oversized text requires adjusting or removing that selection.</summary>
    private static bool IsRunnable(OcrRegionEntry entry) =>
        entry.Status is not (OcrRegionStatus.Recognized or OcrRegionStatus.TooLong);

    /// <summary>Reorder a result and its source together without invoking recognition again.</summary>
    private void MoveCurrent(int delta)
    {
        if (CanEdit && _plan!.Move(delta))
        {
            Refresh();
        }
    }

    /// <summary>Drop the selected result and keep its neighbors in the same relative order.</summary>
    private void RemoveCurrent()
    {
        if (CanEdit && _plan!.Remove())
        {
            Refresh();
        }
    }

    /// <summary>Allow navigation while busy but reserve geometry changes for an idle draft.</summary>
    private void RegionsList_Changed(object? sender, SelectionChangedEventArgs args) =>
        SelectRegion(RegionsList.SelectedIndex);

    /// <summary>Delete the selected row without treating a shortcut as a destructive operation.</summary>
    private void RegionsList_KeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Delete && args.KeyModifiers == KeyModifiers.None && CanEdit)
        {
            args.Handled = true;
            RemoveCurrent();
        }
    }

    /// <summary>Place an editable box in the viewport and return keyboard focus to the canvas.</summary>
    private void AddFrame_Click(object? sender, RoutedEventArgs args) => RegionCanvas.AddFrame();

    /// <summary>Move the selection one position toward the first region.</summary>
    private void Up_Click(object? sender, RoutedEventArgs args) => MoveCurrent(-1);

    /// <summary>Move the selection one position toward the last region.</summary>
    private void Down_Click(object? sender, RoutedEventArgs args) => MoveCurrent(1);

    /// <summary>Remove the selected region without touching the original image.</summary>
    private void Remove_Click(object? sender, RoutedEventArgs args) => RemoveCurrent();

    /// <summary>Show the scale relative to the fitted preview.</summary>
    private void ShowZoom() => ZoomText.Text = $"{RegionCanvas.Zoom * 100:0}%";

    /// <summary>Fit the entire image without changing source coordinates.</summary>
    private void Fit_Click(object? sender, RoutedEventArgs args) => RegionCanvas.Fit();

    /// <summary>Increase magnification at the center of the image area.</summary>
    private void ZoomIn_Click(object? sender, RoutedEventArgs args) => RegionCanvas.ZoomBy(1.25);

    /// <summary>Decrease magnification at the center of the image area.</summary>
    private void ZoomOut_Click(object? sender, RoutedEventArgs args) => RegionCanvas.ZoomBy(0.8);

    /// <summary>Return to the draft without copying or implicitly accepting the selected regions.</summary>
    private void Back_Click(object? sender, RoutedEventArgs args) => Dismiss();

    /// <summary>Pass the reviewed reading order to the editor only after all regions have text.</summary>
    private void Use_Click(object? sender, RoutedEventArgs args)
    {
        if (CanEdit && (uint)Separator.SelectedIndex < Separators.Length &&
            _plan!.Combine(Separators[Separator.SelectedIndex]) is { } text)
        {
            TextRequested?.Invoke(text);
        }
    }

    /// <summary>Reserve one batch until all workers, including the last cancelled call, have finished.</summary>
    private void Recognize_Click(object? sender, RoutedEventArgs args)
    {
        if (!CanEdit || !_worker.IsCompleted || !_plan!.Entries.Any(IsRunnable))
        {
            return;
        }
        RegionCanvas.CancelGesture();
        var moveFocus = RecognizeButton.IsFocused;
        _batch = CancellationTokenSource.CreateLinkedTokenSource(_lifetime!.Token);
        _worker = RecognizeAsync(_plan, _image!, _draft!, _batch);
        if (moveFocus && StopButton.IsEffectivelyVisible)
        {
            StopButton.Focus();
        }
    }

    /// <summary>Stop this batch and retain completed results for the next explicit attempt.</summary>
    private void Stop_Click(object? sender, RoutedEventArgs args) => StopBatch();

    /// <summary>Keep the writer reserved until the recognizer acknowledges cancellation.</summary>
    private void StopBatch()
    {
        _batch?.Cancel();
        StopButton.IsEnabled = false;
    }

    /// <summary>Crop and recognize one region at a time under a shared deadline, independently of the direct OCR path.</summary>
    private async Task RecognizeAsync(OcrRegionPlan plan, OcrRegionImage image, OcrReviewDraft draft,
        CancellationTokenSource batch)
    {
        using var deadline = new CancellationTokenSource(BatchLimit, Clock);
        using var work = CancellationTokenSource.CreateLinkedTokenSource(batch.Token, deadline.Token);
        var token = work.Token;
        string? status = null;
        try
        {
            var pending = Enumerable.Range(0, plan.Entries.Count).Where(i => IsRunnable(plan.Entries[i])).ToArray();
            for (int step = 0; step < pending.Length; step++)
            {
                token.ThrowIfCancellationRequested();
                int index = pending[step];
                if (!plan.Start(index))
                {
                    break;
                }
                Refresh(Label("progress", step + 1, pending.Length));
                var bounds = plan.Entries[index].Bounds;
                OcrResult result;
                try
                {
                    result = await Task.Run(async () =>
                    {
                        var crop = image.Crop(bounds, token);
                        return await draft.RecognizeRegionAsync(crop, token).ConfigureAwait(false);
                    }, token);
                    token.ThrowIfCancellationRequested();
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    result = OcrResult.Failed(string.Empty);
                }
                plan.Complete(index, result);
                if (result.Outcome == OcrOutcome.EngineUnavailable)
                {
                    break;
                }
            }
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            plan.CancelRunning();
            status = Label(deadline.IsCancellationRequested ? "timeout" : "stopped");
        }
        finally
        {
            var moveFocus = StopButton.IsFocused;
            _batch = null;
            batch.Dispose();
            if (_lifetime is { IsCancellationRequested: false })
            {
                Refresh(status);
                if (moveFocus && IsEffectivelyVisible)
                {
                    var next = plan.Ready ? UseButton : RecognizeButton;
                    (next.IsEffectivelyVisible ? next : BackButton).Focus();
                }
            }
        }
    }

    /// <summary>Prioritize the crop, reading order and actions when the review is narrow or short.</summary>
    private void Regions_SizeChanged(object? sender, SizeChangedEventArgs args)
    {
        var compact = args.NewSize.Width < 680 || args.NewSize.Height < 425;
        Page.Margin = new Thickness(compact ? 9 : 18, compact ? 8 : 14);
        Page.RowSpacing = Workspace.ColumnSpacing = compact ? 7 : 12;
        TitleIcon.IsVisible = Guidance.IsVisible = !compact;
        Heading.FontSize = compact ? 15 : 18;
        Workspace.ColumnDefinitions[1].Width = new GridLength(Math.Clamp(args.NewSize.Width * 0.32, 174, 280));
        SeparatorLabel.IsVisible = !compact;
        Grid.SetRow(StatusText, compact ? 0 : 1);
        Grid.SetColumn(StatusText, compact ? 0 : 1);
        Grid.SetColumnSpan(StatusText, compact ? 3 : 1);
        StatusText.Margin = compact ? new Thickness(0, 0, 0, 5) : default;
    }

    /// <summary>Join pending image and OCR work before releasing the source, preview and private results.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_lifetime is not { } lifetime)
        {
            return;
        }
        lifetime.Cancel();
        try
        {
            await _worker;
        }
        finally
        {
            RegionCanvas.End();
            ReleaseRegionTextEditor();
            RegionsList.Items.Clear();
            _image?.Dispose();
            _image = null;
            _draft = null;
            _plan = null;
            _lifetime = null;
            lifetime.Dispose();
        }
    }
}
