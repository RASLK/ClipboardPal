using System.ComponentModel;
using Avalonia.Controls;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal;

internal partial class MainWindow
{
    private const int MaxPaletteDetectionCharacters = 2 * 1024 * 1024;
    private CancellationTokenSource? _paletteDetection;
    private IReadOnlyList<TextAction> _paletteActions = [];
    private string? _paletteText;
    private IReadOnlyList<ClipList> _paletteWorkspaces = [];
    private bool _openingPaletteWorkspace;

    /// <summary>Returns text or OCR only from a live, visible card allowed by current privacy settings.</summary>
    /// <param name="item">Candidate card from the visible search results</param>
    /// <returns>Plain text or recognized image text when the card is eligible and has content, otherwise <c>null</c></returns>
    private string? ContextText(ClipItem? item)
    {
        if (_viewModel.IsSearching || _viewModel.IsTrashSpace || item is null ||
            !_viewModel.FilteredItems.Contains(item) || !CanUseMarkedItem(item))
        {
            return null;
        }
        var text = item.IsImage ? item.OcrText : item.Text;
        return string.IsNullOrEmpty(text) ? null : text;
    }

    /// <summary>Tracks the exact selected card and text version while the palette is open.</summary>
    private void UpdatePaletteContext()
    {
        var workspace = ActiveWorkspaceLabel();
        PaletteWorkspace.Text = string.Format(_l10n["context.current"], workspace);
        ToolTip.SetTip(PaletteWorkspace, PaletteWorkspace.Text);
        var current = _viewModel.SelectedOrFirst();
        var text = _toolsOpen ? null : ContextText(current);
        if (ReferenceEquals(_paletteItem, current) && ReferenceEquals(_paletteText, text))
        {
            return;
        }
        TrackPaletteItem(current);
        _paletteText = text;
        _paletteActions = [];
        _paletteDetection?.Cancel();
        if (text is { Length: <= MaxPaletteDetectionCharacters })
        {
            _ = DetectPaletteActionsAsync(text);
        }
    }

    /// <summary>Observes in-place text or OCR changes only while the card supplies palette actions.</summary>
    /// <param name="item">Card to observe, or <c>null</c> to remove the previous subscription</param>
    private void TrackPaletteItem(ClipItem? item)
    {
        if (_paletteItem is not null)
        {
            _paletteItem.PropertyChanged -= PaletteItem_Changed;
        }
        _paletteItem = item;
        if (item is not null)
        {
            item.PropertyChanged += PaletteItem_Changed;
        }
    }

    /// <summary>Rechecks text when OCR finishes or the card's content or source changes.</summary>
    /// <param name="sender">Card currently supplying the text context</param>
    /// <param name="e">Change notification checked for text, OCR text, or source application changes</param>
    private void PaletteItem_Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ClipItem.Text) or nameof(ClipItem.OcrText) or nameof(ClipItem.SourceApp))
        {
            SchedulePaletteRefresh();
        }
    }

    /// <summary>Refreshes eligible actions when a source becomes excluded.</summary>
    /// <param name="sender">Application settings that changed</param>
    /// <param name="e">Change notification checked for application exclusions or the visibility of excluded history</param>
    private void PalettePrivacy_Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppSettings.ExcludedApps) or nameof(AppSettings.HideExcludedAppHistory))
        {
            SchedulePaletteRefresh();
        }
    }

    /// <summary>Runs local format detection off the UI thread after selection settles.</summary>
    /// <param name="input">Captured text to inspect for suitable local transformations</param>
    private async Task DetectPaletteActionsAsync(string input)
    {
        using var request = new CancellationTokenSource();
        _paletteDetection = request;
        var token = request.Token;
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(80), token);
            var actions = await Task.Run(() => TextActions.Detect(input, token), token);
            if (!token.IsCancellationRequested)
            {
                _paletteActions = actions;
                RefreshCommandPalette();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_paletteDetection, request))
            {
                _paletteDetection = null;
            }
        }
    }

    /// <summary>Releases card references and stops any detection belonging to the closed palette.</summary>
    private void ClearPaletteContext()
    {
        _paletteDetection?.Cancel();
        _paletteDetection = null;
        TrackPaletteItem(null);
        _paletteText = null;
        _paletteActions = [];
        _paletteWorkspaces = [];
        _openingPaletteWorkspace = false;
        PaletteWorkspace.Text = null;
        ToolTip.SetTip(PaletteWorkspace, null);
    }

    /// <summary>Places draft transformations and explicit space exits near the top of the palette.</summary>
    /// <returns>Detected draft transformations followed by available built-in workspace destinations</returns>
    private IEnumerable<PaletteResult> ContextPaletteResults()
    {
        foreach (var action in _paletteActions)
        {
            var caption = string.Format(_l10n["context.draft"], _l10n[$"tools.action.{action}"]);
            yield return new PaletteResult(new PaletteEntry(caption, string.Empty, GlyphRole.Edit), Transformation: action,
                Source: PaletteCard);
        }
        if (!_viewModel.IsHistorySpace || _viewModel.HasActiveCollection)
        {
            var caption = _l10n[_viewModel.HasActiveCollection ? "context.history.leave" : "tab.history"];
            yield return new PaletteResult(new PaletteEntry(caption, string.Empty, GlyphRole.History), Space: PanelSpace.History);
        }
        if (!_viewModel.IsQueueSpace)
        {
            yield return new PaletteResult(new PaletteEntry(_l10n["context.queue.main"], string.Empty, GlyphRole.Queue),
                Space: PanelSpace.Queue);
        }
        if (!_viewModel.IsTrashSpace)
        {
            yield return new PaletteResult(new PaletteEntry(_l10n["tab.trash"], string.Empty, GlyphRole.Delete), Space: PanelSpace.Trash);
        }
    }

    /// <summary>Adds saved workspaces as direct choices, with the type distinguishing equal names.</summary>
    /// <returns>Labeled entries for saved lists other than the active list</returns>
    private IEnumerable<PaletteResult> SavedWorkspacePaletteResults()
    {
        var active = CurrentPaletteScope().ListId;
        foreach (var list in _paletteWorkspaces)
        {
            if (list.Id != active)
            {
                var icon = list.Kind == ClipListKind.Collection ? GlyphRole.History : GlyphRole.Queue;
                yield return new PaletteResult(new PaletteEntry(NamedWorkspaceLabel(list), string.Empty, icon), List: list);
            }
        }
    }

    /// <summary>Identifies the displayed base space and any active list within it.</summary>
    /// <returns>Current base space and the active collection or named queue identifier, if any</returns>
    private (PanelSpace Space, Guid? ListId) CurrentPaletteScope() => (_viewModel.Space,
        _viewModel.ActiveCollection?.Id ?? (_viewModel.IsNamedQueueSpace ? _viewModel.NamedQueueId : null));

    /// <summary>Names the active workspace without relying on selection color or the visible result count.</summary>
    /// <returns>Localized workspace label with the user-defined list name when a named workspace is active</returns>
    private string ActiveWorkspaceLabel()
    {
        var list = _viewModel.ActiveCollection ?? (_viewModel.IsNamedQueueSpace ? _viewModel.NamedQueue : null);
        return list is not null ? NamedWorkspaceLabel(list) : _l10n[_viewModel.Space switch
        {
            PanelSpace.Queue => "context.queue.main",
            PanelSpace.Trash => "tab.trash",
            _ => "tab.history"
        }];
    }

    /// <summary>Prefixes a user-defined name with its localized workspace type.</summary>
    /// <param name="list">Named collection or queue to display</param>
    /// <returns>User-defined name paired with the localized workspace kind</returns>
    private string NamedWorkspaceLabel(ClipList list) =>
        string.Format(_l10n[list.Kind == ClipListKind.Collection ? "context.collection" : "context.queue"], list.Name);

    /// <summary>Loads the library without allowing a read from an earlier palette to publish into a later one.</summary>
    /// <param name="session">Token canceled when the palette session ends</param>
    private async Task LoadPaletteWorkspacesAsync(CancellationToken session)
    {
        var result = await ReadPaletteWorkspacesAsync(session);
        if (!session.IsCancellationRequested && result is { Status: ClipListStatus.Success })
        {
            _paletteWorkspaces = result.Lists;
            RefreshCommandPalette();
        }
    }

    /// <summary>Reads definitions after in-flight list writes and bounds the wait to remain dismissible.</summary>
    /// <param name="session">Token canceled when the palette session ends</param>
    /// <returns>List store result with its access status, or <c>null</c> if the session or time limit cancels the read</returns>
    private async Task<ClipListResult?> ReadPaletteWorkspacesAsync(CancellationToken session)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(session);
        request.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var store = _viewModel.BindCollectionStore(CollectionStore, null, _queueHandoff?.Task);
            return await store.LoadAsync(request.Token).WaitAsync(request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Dispatches a local draft or workspace action after validating the exact source at confirmation.</summary>
    /// <param name="result">Selected draft transformation or workspace destination</param>
    /// <param name="item">Card associated with a draft transformation, if any</param>
    private async Task ExecuteContextPaletteResultAsync(PaletteResult result, ClipItem? item)
    {
        if (result.Transformation is { } transformation)
        {
            var input = ContextText(item);
            if (_toolsOpen || input is null || !ReferenceEquals(item, _viewModel.SelectedOrFirst()) ||
                !ReferenceEquals(input, _paletteText))
            {
                RefreshCommandPalette();
                return;
            }
            CloseCommandPalette(restoreFocus: false);
            ShowToolsEditor(new TextToolsWindow(
                parts: [input],
                l10n: _l10n,
                clipboard: _clipboard,
                initialAction: transformation));
        }
        else if (result.Space is { } space)
        {
            CloseCommandPalette(restoreFocus: true);
            switch (space)
            {
                case PanelSpace.History:
                    _viewModel.OpenHistoryWorkspace();
                    break;
                case PanelSpace.Queue:
                    _viewModel.OpenMainQueueWorkspace();
                    break;
                case PanelSpace.Trash:
                    _viewModel.Space = PanelSpace.Trash;
                    break;
            }
        }
        else if (result.List is { } list)
        {
            await OpenPaletteWorkspaceAsync(list);
        }
    }

    /// <summary>Resolves the chosen list again so a pending change or deletion cannot open an obsolete revision.</summary>
    /// <param name="list">Named workspace entry whose identifier and kind must match a fresh library read</param>
    private async Task OpenPaletteWorkspaceAsync(ClipList list)
    {
        if (_openingPaletteWorkspace || _paletteLifetime is not { } lifetime)
        {
            return;
        }
        _openingPaletteWorkspace = true;
        UpdatePaletteRun();
        var outgoing = CurrentPaletteScope();
        var session = lifetime.Token;
        var result = await ReadPaletteWorkspacesAsync(session);
        if (session.IsCancellationRequested)
        {
            return;
        }
        _openingPaletteWorkspace = false;
        UpdatePaletteRun();
        var selected = PaletteResults.SelectedIndex;
        if (outgoing != CurrentPaletteScope() || selected < 0 || selected >= _paletteResults.Length ||
            _paletteResults[selected].List?.Id != list.Id)
        {
            return;
        }
        var latest = result is { Status: ClipListStatus.Success } ?
            result.Lists.FirstOrDefault(candidate => candidate.Id == list.Id && candidate.Kind == list.Kind) : null;
        CloseCommandPalette(restoreFocus: true);
        if (latest is null)
        {
            var message = result is { Status: ClipListStatus.Success } ? "context.workspace.removed" : "context.workspace.unavailable";
            _viewModel.ShowToast(
                message: _l10n[message],
                actionText: null,
                action: null,
                duration: TimeSpan.FromSeconds(4));
            return;
        }
        if (latest.Kind == ClipListKind.Collection)
        {
            _viewModel.OpenCollection(latest, restoreSearch: true);
        }
        else
        {
            _viewModel.OpenNamedQueue(latest);
        }
    }
}
