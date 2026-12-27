using System.Globalization;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal;

internal partial class SettingsWindow
{
    /// <summary>Shows the reviewed count and destination while the settings owner is open.</summary>
    private Task<bool> ConfirmHistoryRetentionAsync(HistoryRetentionPreview preview)
    {
        if (!IsVisible || _storageClosed)
        {
            return Task.FromResult(false);
        }

        var loc = _vm.Loc;
        var message = preview.Total == 0 ? loc["history.retention.none"] : string.Format(CultureInfo.CurrentCulture,
            loc[preview.SkipTrash ? "history.retention.delete" : "history.retention.trash"], preview.Total);
        return ShowConfirmDialogAsync(message, loc["history.retention.apply"]);
    }
}
