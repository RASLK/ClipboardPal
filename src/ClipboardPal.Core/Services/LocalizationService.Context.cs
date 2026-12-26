namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers command palette labels for local drafts and workspaces.</summary>
    private static void AddContextTranslations()
    {
        Translate(
            key: "context.draft",
            english: "{0} in draft",
            russian: "{0} в черновике",
            german: "{0} im Entwurf",
            french: "{0} dans le brouillon",
            chinese: "在草稿中{0}",
            japanese: "下書きで{0}");
        Translate(
            key: "context.current",
            english: "Current: {0}",
            russian: "Открыто: {0}",
            german: "Aktiv: {0}",
            french: "Espace actif : {0}",
            chinese: "当前：{0}",
            japanese: "現在：{0}");
        Translate(
            key: "context.collection",
            english: "Collection · {0}",
            russian: "Коллекция · {0}",
            german: "Sammlung · {0}",
            french: "Collection · {0}",
            chinese: "收藏集 · {0}",
            japanese: "コレクション · {0}");
        Translate(
            key: "context.queue",
            english: "Queue · {0}",
            russian: "Очередь · {0}",
            german: "Warteschlange · {0}",
            french: "File · {0}",
            chinese: "队列 · {0}",
            japanese: "キュー · {0}");
        Translate(
            key: "context.queue.main",
            english: "Main queue",
            russian: "Основная очередь",
            german: "Hauptwarteschlange",
            french: "File principale",
            chinese: "主队列",
            japanese: "メインキュー");
        Translate(
            key: "context.history.leave",
            english: "Return to all history",
            russian: "Вернуться ко всей истории",
            german: "Zum gesamten Verlauf",
            french: "Revenir à tout l’historique",
            chinese: "返回全部历史记录",
            japanese: "履歴全体に戻る");
        Translate(
            key: "context.workspace.removed",
            english: "This workspace has been removed.",
            russian: "Эта рабочая область удалена.",
            german: "Dieser Arbeitsbereich wurde entfernt.",
            french: "Cet espace a été supprimé.",
            chinese: "此工作区已删除。",
            japanese: "この作業スペースは削除されました。");
        Translate(
            key: "context.workspace.unavailable",
            english: "The workspace could not be opened.",
            russian: "Не удалось открыть рабочую область.",
            german: "Der Arbeitsbereich konnte nicht geöffnet werden.",
            french: "Impossible d’ouvrir cet espace.",
            chinese: "无法打开工作区。",
            japanese: "作業スペースを開けませんでした。");
    }
}
