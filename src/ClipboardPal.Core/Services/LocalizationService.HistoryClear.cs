namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers the labels, consequences and outcomes for clearing history in all supported languages.</summary>
    private static void AddHistoryClearTranslations()
    {
        Translate("history.purge.open", "Review and clear…", "Проверить и очистить…", "Prüfen und leeren…",
            "Vérifier et effacer…", "检查后清空…", "確認して消去…");
        Translate("history.purge.title", "Clear all history?", "Очистить всю историю?", "Gesamten Verlauf leeren?",
            "Effacer tout l’historique ?", "清空全部历史记录？", "履歴をすべて消去しますか？");
        Translate("history.purge.total", "Cards to remove", "Будет удалено карточек", "Zu löschende Karten",
            "Cartes à supprimer", "将删除的卡片数", "削除するカード数");
        Translate("history.purge.active", "In history", "В истории", "Im Verlauf", "Dans l’historique", "在历史记录中", "履歴内");
        Translate("history.purge.trash", "In trash", "В корзине", "Im Papierkorb", "Dans la corbeille", "在回收站中", "ゴミ箱内");
        Translate("history.purge.unavailable", "Hidden (missing PNGs)", "Скрыто (нет PNG)", "Ausgeblendet (fehlende PNG-Dateien)",
            "Masquées (PNG manquants)", "已隐藏（缺少 PNG 文件）", "非表示（PNG ファイルなし）");
        Translate("history.purge.pinned", "Of these, pinned", "Из них закреплено", "Davon angeheftet",
            "Dont épinglées", "其中已固定", "うちピン留め済み");
        Translate("history.purge.queued", "Of these, in the main queue", "Из них в основной очереди", "Davon in der Hauptwarteschlange",
            "Dont dans la file principale", "其中在主队列中", "うちメインキュー内");
        Translate("history.purge.consequence",
            "Cards and ClipboardPal’s recovery copy will be permanently deleted. The system clipboard keeps its contents.",
            "Карточки и копия ClipboardPal для восстановления будут удалены безвозвратно. Содержимое системного буфера обмена сохранится.",
            "Karten und die Wiederherstellungskopie von ClipboardPal werden endgültig gelöscht. Der Inhalt der Systemzwischenablage bleibt erhalten.",
            "Les cartes et la copie de récupération de ClipboardPal seront définitivement supprimées. Le contenu du presse-papiers système est conservé.",
            "卡片和 ClipboardPal 的恢复副本将永久删除。系统剪贴板保留原有内容。",
            "カードと ClipboardPal の復元用コピーは完全に削除されます。システムのクリップボードの内容は保持されます。");
        Translate("history.purge.retained",
            "Archives of damaged history and exported copies will remain. Collections and named queues stay in place without the deleted cards.",
            "Архивы повреждённой истории и экспортированные копии останутся. Коллекции и именованные очереди сохранятся, а удалённые карточки исчезнут из них.",
            "Archive beschädigter Verläufe und exportierte Kopien bleiben erhalten. Sammlungen und benannte Warteschlangen bleiben bestehen. Gelöschte Karten werden daraus entfernt.",
            "Les archives d’historiques endommagés et les copies exportées sont conservées. Les collections et les files nommées restent disponibles. Les cartes supprimées en sont retirées.",
            "损坏历史记录的归档和已导出的副本会保留。收藏集和已命名的队列仍会保留，已删除的卡片会从中移除。",
            "破損した履歴のアーカイブとエクスポート済みのコピーは残ります。コレクションと名前付きキューは残り、削除したカードはそこから取り除かれます。");
        Translate("history.purge.confirm", "Clear history", "Очистить историю", "Verlauf leeren",
            "Effacer l’historique", "清空历史记录", "履歴を消去");
        Translate("history.purge.stale",
            "The card list changed. Nothing was deleted. Open the preview again.",
            "Список карточек изменился. Ничего не удалено. Откройте предпросмотр заново.",
            "Die Kartenliste hat sich geändert. Es wurde nichts gelöscht. Öffnen Sie die Vorschau erneut.",
            "La liste des cartes a changé. Rien n’a été supprimé. Rouvrez l’aperçu.",
            "卡片列表已更改。未删除任何卡片，请重新打开预览。",
            "カードの一覧が変わりました。削除は行われていません。プレビューを開き直してください。");
        Translate("history.purge.done", "Cards from the confirmed preview were removed.", "Карточки из подтверждённого списка удалены.",
            "Die Karten aus der bestätigten Vorschau wurden gelöscht.", "Les cartes de l’aperçu confirmé ont été supprimées.",
            "确认要删除的卡片已移除。", "プレビューで確認したカードを削除しました。");
        Translate("history.purge.pending", "Cards removed. File cleanup still needs to be retried.",
            "Карточки удалены. Очистку файлов нужно повторить.",
            "Die Karten wurden gelöscht. Die Dateibereinigung muss erneut versucht werden.",
            "Les cartes ont été supprimées. Le nettoyage des fichiers reste à relancer.",
            "卡片已删除，文件清理尚待重试。", "カードを削除しました。ファイルの削除は再試行が必要です。");
        Translate("history.purge.failed", "Could not clear history. Check its contents.", "Не удалось очистить историю. Проверьте её содержимое.",
            "Der Verlauf konnte nicht geleert werden. Prüfen Sie den Verlauf.", "Impossible d’effacer l’historique. Vérifiez son contenu.",
            "无法清空历史记录，请检查历史记录内容。", "履歴を消去できませんでした。履歴の内容を確認してください。");
        Translate("history.purge.blocked", "History can’t be cleared right now. Check its status.", "Сейчас очистка недоступна. Проверьте состояние истории.",
            "Der Verlauf kann derzeit nicht geleert werden. Prüfen Sie seinen Status.", "L’historique ne peut pas être effacé pour le moment. Vérifiez son état.",
            "目前无法清空历史记录，请检查其状态。", "現在は履歴を消去できません。履歴の状態を確認してください。");
        Translate("history.purge.busy", "Clearing history…", "Очищаем историю…", "Verlauf wird geleert…",
            "Effacement de l’historique…", "正在清空历史记录…", "履歴を消去中…");
        Translate("tray.clear", "Clear unpinned history", "Удалить незакреплённые из истории", "Nicht angeheftete Einträge aus dem Verlauf löschen",
            "Effacer les cartes non épinglées de l’historique", "清除历史记录中未固定的卡片", "履歴のピン留めされていないカードを削除");
        Translate("history.panelClear.unpinned.title", "Delete unpinned cards?", "Удалить незакреплённые карточки?", "Nicht angeheftete Karten löschen?",
            "Supprimer les cartes non épinglées ?", "删除未固定的卡片？", "ピン留めされていないカードを削除しますか？");
        Translate("history.panelClear.trash.title", "Empty the trash?", "Очистить корзину?", "Papierkorb leeren?",
            "Vider la corbeille ?", "清空回收站？", "ゴミ箱を空にしますか？");
        Translate("history.panelClear.unpinned.consequence",
            "All unpinned cards in history will be permanently deleted, even those outside the current search or filters. Their PNG files are deleted if no remaining card uses them.",
            "Все незакреплённые карточки в истории будут удалены безвозвратно, включая карточки за пределами текущего поиска и фильтров. Их PNG-файлы удаляются, если на них больше не ссылается ни одна карточка.",
            "Alle nicht angehefteten Karten im Verlauf werden endgültig gelöscht, auch außerhalb der aktuellen Suche oder Filter. Ihre PNG-Dateien werden gelöscht, wenn keine verbleibende Karte sie verwendet.",
            "Toutes les cartes non épinglées de l’historique seront supprimées définitivement, même si elles sont exclues par la recherche ou les filtres actuels. Leurs fichiers PNG sont supprimés si aucune carte restante ne les utilise.",
            "历史记录中所有未固定的卡片都将永久删除，包括当前搜索或筛选条件未显示的卡片。若没有保留的卡片使用对应的 PNG 文件，这些文件也会删除。",
            "履歴内のピン留めされていないカードは、現在の検索やフィルターの対象外のものも含め、すべて完全に削除されます。残るカードが使っていない PNG ファイルも削除されます。");
        Translate("history.panelClear.trash.consequence",
            "All cards in the trash will be permanently deleted, even those outside the current search or filters. Their PNG files are deleted if no remaining card uses them.",
            "Все карточки в корзине будут удалены безвозвратно, включая карточки за пределами текущего поиска и фильтров. Их PNG-файлы удаляются, если на них больше не ссылается ни одна карточка.",
            "Alle Karten im Papierkorb werden endgültig gelöscht, auch außerhalb der aktuellen Suche oder Filter. Ihre PNG-Dateien werden gelöscht, wenn keine verbleibende Karte sie verwendet.",
            "Toutes les cartes de la corbeille seront supprimées définitivement, même si elles sont exclues par la recherche ou les filtres actuels. Leurs fichiers PNG sont supprimés si aucune carte restante ne les utilise.",
            "回收站中的所有卡片都将永久删除，包括当前搜索或筛选条件未显示的卡片。若没有保留的卡片使用对应的 PNG 文件，这些文件也会删除。",
            "ゴミ箱内のカードは、現在の検索やフィルターの対象外のものも含め、すべて完全に削除されます。残るカードが使っていない PNG ファイルも削除されます。");
        Translate("history.panelClear.retained",
            "Pinned history cards, records hidden because PNG files were missing at startup, the system clipboard and archives are kept.",
            "Закреплённые карточки в истории, записи, скрытые из-за отсутствующих при запуске PNG-файлов, содержимое системного буфера обмена и архивы сохраняются.",
            "Angeheftete Karten im Verlauf, wegen beim Start fehlender PNG-Dateien ausgeblendete Einträge, die Systemzwischenablage und Archive bleiben erhalten.",
            "Les cartes épinglées de l’historique, les entrées masquées parce que leurs fichiers PNG manquaient au démarrage, le presse-papiers système et les archives sont conservés.",
            "历史记录中已固定的卡片、因启动时缺少 PNG 文件而隐藏的记录、系统剪贴板的内容和归档都会保留。",
            "履歴内のピン留めしたカード、起動時に PNG ファイルがなく非表示になった記録、システムのクリップボードの内容、アーカイブは保持されます。");
        Translate("history.panelClear.unpinned.confirm", "Delete permanently", "Удалить безвозвратно", "Endgültig löschen",
            "Supprimer définitivement", "永久删除", "完全に削除");
        Translate("history.panelClear.trash.confirm", "Empty trash", "Очистить корзину", "Papierkorb leeren",
            "Vider la corbeille", "清空回收站", "ゴミ箱を空にする");
        Translate("history.panelClear.stale",
            "This preview is out of date. Nothing was deleted. Close it and open a new preview.",
            "Предпросмотр устарел. Ничего не удалено. Закройте его и откройте новый.",
            "Diese Vorschau ist nicht mehr aktuell. Es wurde nichts gelöscht. Schließen Sie sie und öffnen Sie eine neue Vorschau.",
            "Cet aperçu n’est plus à jour. Rien n’a été supprimé. Fermez-le et ouvrez un nouvel aperçu.",
            "此预览已过时。未删除任何卡片。请关闭它并打开新的预览。",
            "このプレビューは最新ではありません。削除は行われていません。閉じてから新しいプレビューを開いてください。");
    }
}
