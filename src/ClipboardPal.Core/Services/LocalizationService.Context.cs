namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers command palette labels for local drafts and workspaces.</summary>
    private static void AddContextTranslations()
    {
        Translate("context.draft", "{0} in draft", "{0} в черновике", "{0} im Entwurf", "{0} dans le brouillon", "在草稿中{0}", "下書きで{0}");
        Translate("context.current", "Current: {0}", "Открыто: {0}", "Aktiv: {0}", "Espace actif : {0}", "当前：{0}", "現在：{0}");
        Translate("context.collection", "Collection · {0}", "Коллекция · {0}", "Sammlung · {0}", "Collection · {0}", "收藏集 · {0}", "コレクション · {0}");
        Translate("context.queue", "Queue · {0}", "Очередь · {0}", "Warteschlange · {0}", "File · {0}", "队列 · {0}", "キュー · {0}");
        Translate("context.queue.main", "Main queue", "Основная очередь", "Hauptwarteschlange", "File principale", "主队列", "メインキュー");
        Translate("context.history.leave", "Return to all history", "Вернуться ко всей истории", "Zum gesamten Verlauf", "Revenir à tout l’historique", "返回全部历史记录", "履歴全体に戻る");
        Translate("context.workspace.removed", "This workspace has been removed.", "Эта рабочая область удалена.", "Dieser Arbeitsbereich wurde entfernt.",
            "Cet espace a été supprimé.", "此工作区已删除。", "この作業スペースは削除されました。");
        Translate("context.workspace.unavailable", "The workspace could not be opened.", "Не удалось открыть рабочую область.",
            "Der Arbeitsbereich konnte nicht geöffnet werden.", "Impossible d’ouvrir cet espace.", "无法打开工作区。", "作業スペースを開けませんでした。");
    }
}
