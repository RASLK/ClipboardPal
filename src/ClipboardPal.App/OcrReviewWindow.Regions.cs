using Avalonia.Input;
using Avalonia.Interactivity;
using ClipboardPal.Core.Services;

namespace ClipboardPal;

/// <summary>Keeps region selection and the editable draft in one review with one publication boundary.</summary>
internal partial class OcrReviewWindow
{
    private bool _hasRegionDraft;
    private bool _escapeHeld;

    internal OcrRegionsView? RegionsView { get; private set; }
    internal TimeProvider BatchClock { get; init; } = TimeProvider.System;

    /// <summary>Allow another Escape action only after the previous press has ended.</summary>
    private void Window_KeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _escapeHeld = false;
        }
    }

    /// <summary>Reuse the same crop, region geometry and completed results across visits.</summary>
    private void Regions_Click(object? sender, RoutedEventArgs e) => OpenRegions();

    /// <summary>Open a private workspace without rerunning OCR or reading the desktop again.</summary>
    private void OpenRegions()
    {
        if (!RegionsButton.IsEnabled || _operation is not { IsCancellationRequested: false } operation)
        {
            return;
        }
        Title = _l10n["shot.ocr.zones.title"];
        DraftPage.IsVisible = false;
        RegionsHost.IsVisible = true;
        UpdateDraftControls();
        bool canReturn = !_draft.StartsWithRegions || _hasRegionDraft;
        if (RegionsView is null)
        {
            RegionsView = new OcrRegionsView { Clock = BatchClock };
            RegionsView.BackRequested += LeaveRegions;
            RegionsView.TextRequested += ReviewRegionText;
            RegionsHost.Child = RegionsView;
            RegionsView.Begin(_draft, _l10n, canReturn, operation.Token);
        }
        else
        {
            RegionsView.UpdateBack(canReturn);
            RegionsView.RegionCanvas.Focus();
        }
    }

    /// <summary>Cancel a direct request or return to an existing draft with all its edits intact.</summary>
    private void LeaveRegions()
    {
        if (!_draft.StartsWithRegions || _hasRegionDraft)
        {
            ShowDraft();
            Editor.Focus();
        }
        else
        {
            Close();
        }
    }

    /// <summary>Restore the draft page while preserving the private canvas in the visual tree.</summary>
    private void ShowDraft()
    {
        Title = _l10n["shot.ocr.review"];
        RegionsHost.IsVisible = false;
        DraftPage.IsVisible = true;
        UpdateDraftControls();
    }

    /// <summary>Initialize an empty review once. Always preview a change to an existing draft before applying it.</summary>
    private void ReviewRegionText(string text)
    {
        if (!RegionsHost.IsVisible || _operation is not { IsCancellationRequested: false })
        {
            return;
        }
        if (_draft.StartsWithRegions && !_hasRegionDraft)
        {
            _hasRegionDraft = true;
            RegionPreview.Source = RegionsView!.Preview;
            OriginalText.Text = Editor.Text = text;
            LeaveRegions();
            return;
        }

        _format = (OcrReviewDraftMode.Text, Editor.Text ?? string.Empty, text);
        EditorLabel.Text = _l10n["shot.ocr.zones.title"];
        FormatTools.IsVisible = false;
        FormatHint.Text = _l10n["shot.ocr.zones.candidate"];
        AppendRegionsButton.IsVisible = true;
        ApplyPreviewButton.Content = _l10n["shot.ocr.zones.replace"];
        SetTextView(PreviewText, OcrReviewDraftMode.Text);
        PreviewText.Text = text;
        Editor.IsVisible = false;
        FormatPreview.IsVisible = true;
        ShowDraft();
        PreviewText.Focus();
    }

    /// <summary>Append on a new line without trimming or reformatting the user's input.</summary>
    private void AppendRegions_Click(object? sender, RoutedEventArgs e)
    {
        if (!AppendRegionsButton.IsVisible || _format is not { } format)
        {
            return;
        }
        if (string.Equals(format.Input, Editor.Text ?? string.Empty, StringComparison.Ordinal))
        {
            var input = format.Input;
            var separator = input.Length == 0 || input[^1] is '\r' or '\n' ? string.Empty : "\n";
            Editor.Text = string.Concat(input, separator, format.Output);
        }
        CloseFormatPreview();
    }
}
