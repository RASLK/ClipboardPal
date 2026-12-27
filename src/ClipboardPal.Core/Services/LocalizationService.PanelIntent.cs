namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers paste rejection feedback and compact labels for the primary command.</summary>
    private static void AddPanelIntentTranslations()
    {
        Translate("paste.rejected", "Automatic paste failed. Check the intended window.",
            "Автовставка не удалась. Проверьте нужное окно.",
            "Automatisches Einfügen fehlgeschlagen. Prüfen Sie das gewünschte Fenster.",
            "Le collage automatique a échoué. Vérifiez la fenêtre cible.",
            "自动粘贴失败。请检查目标窗口。", "自動ペーストに失敗しました。目的のウィンドウを確認してください。");
        Translate("panel.action.restoreCompact", "Restore", "Восстановить", "Wiederherstellen", "Restaurer", "恢复", "復元");
        Translate("panel.action.compareCompact", "Compare", "Сравнить", "Vergleichen", "Comparer", "比较", "比較");
        Translate("panel.action.toolsCompact", "Text tools", "Обработка", "Textwerkzeuge", "Outils texte", "文本工具", "テキストツール");
    }
}
