namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers panel navigation and recovery commands for ordered lists.</summary>
    private static void AddNamedQueueTranslations()
    {
        Translate("namedQueue.empty",
            "Choose a history card, then open Filters → Named queues to add it here.",
            "Выберите карточку в истории и добавьте её через «Фильтры → Именованные очереди».",
            "Wählen Sie eine Karte im Verlauf und dann Filter → Benannte Warteschlangen.",
            "Sélectionnez une carte de l’historique, puis ouvrez Filtres → Files d’attente nommées.",
            "在历史记录中选择一张卡片，然后通过筛选 → 命名队列添加。", "履歴でカードを選択し、フィルター → 名前付きキューから追加します。");
        Translate("namedQueue.leave", "Return to main queue", "Вернуться к основной очереди",
            "Zurück zur Hauptwarteschlange", "Revenir à la file principale", "返回主队列", "メインキューに戻る");
        Translate("namedQueue.stale",
            "Queue update failed. Check the order before pasting again.",
            "Очередь не обновилась. Проверьте порядок перед следующей вставкой.",
            "Die Warteschlange wurde nicht aktualisiert. Prüfen Sie vor dem Einfügen die Reihenfolge.",
            "Échec de la mise à jour. Vérifiez l’ordre avant de coller à nouveau.",
            "队列更新失败。请在再次粘贴前检查顺序。", "キューを更新できませんでした。次にペーストする前に順序を確認してください。");
        Translate("namedQueue.review", "Review queue", "Проверить очередь", "Warteschlange prüfen",
            "Vérifier la file", "检查队列", "キューを確認");
    }
}
