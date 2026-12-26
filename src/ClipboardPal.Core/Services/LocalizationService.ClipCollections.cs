namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers collection and named queue editor messages in all supported languages.</summary>
    static partial void AddClipCollectionTranslations()
    {
        Translate("clipList.title", "Collections", "Коллекции", "Sammlungen", "Collections", "收藏集", "コレクション");
        Translate("clipList.leave", "Leave collection", "Выйти из коллекции", "Sammlung verlassen", "Quitter la collection", "退出收藏集", "コレクションを閉じる");
        Translate("clipList.clearBlocked", "Leave the collection to clear history.", "Чтобы очистить историю, выйдите из коллекции.", "Verlassen Sie die Sammlung, um den Verlauf zu leeren.", "Quittez la collection pour effacer l’historique.", "请先退出收藏集，再清空历史记录。", "履歴を消去するには、コレクションを閉じてください。");
        Translate("clipList.new", "New collection", "Новая коллекция", "Neue Sammlung", "Nouvelle collection", "新建收藏集", "新しいコレクション");
        Translate("clipList.empty", "Create a collection to group cards from your history.", "Создайте коллекцию, чтобы сгруппировать карточки из истории.", "Erstellen Sie eine Sammlung, um Karten aus dem Verlauf zu gruppieren.", "Créez une collection pour regrouper des cartes de votre historique.", "创建收藏集，将历史记录中的卡片归组。", "コレクションを作成して、履歴のカードをまとめましょう。");
        Translate("clipList.open", "Open", "Открыть", "Öffnen", "Ouvrir", "打开", "開く");
        Translate("clipList.add", "Add selected card", "Добавить выбранную карточку", "Ausgewählte Karte hinzufügen", "Ajouter la carte sélectionnée", "添加所选卡片", "選択したカードを追加");
        Translate("clipList.remove", "Remove from collection", "Убрать из коллекции", "Aus Sammlung entfernen", "Retirer de la collection", "从收藏集中移除", "コレクションから外す");
        Translate("clipList.removeSelected", "Remove selected card", "Убрать выбранную карточку", "Ausgewählte Karte entfernen", "Retirer la carte sélectionnée", "移除所选卡片", "選択したカードを外す");
        Translate("clipList.rename", "Rename", "Переименовать", "Umbenennen", "Renommer", "重命名", "名前を変更");
        Translate("clipList.delete", "Delete collection", "Удалить коллекцию", "Sammlung löschen", "Supprimer la collection", "删除收藏集", "コレクションを削除");
        Translate("clipList.name", "Collection name", "Название коллекции", "Name der Sammlung", "Nom de la collection", "收藏集名称", "コレクション名");
        Translate("clipList.create", "Create", "Создать", "Erstellen", "Créer", "创建", "作成");
        Translate("clipList.saveName", "Save name", "Сохранить название", "Namen speichern", "Enregistrer le nom", "保存名称", "名前を保存");
        Translate("clipList.deleteConfirm",
            "Delete “{0}”? Its cards will stay in your history.",
            "Удалить «{0}»? Карточки останутся в истории.",
            "„{0}“ löschen? Die Karten bleiben im Verlauf.",
            "Supprimer « {0} » ? Les cartes resteront dans votre historique.",
            "删除“{0}”？其中的卡片会保留在历史记录中。",
            "「{0}」を削除しますか？カードは履歴に残ります。");
        Translate("clipList.reload", "Reload collections", "Загрузить снова", "Sammlungen neu laden", "Recharger les collections", "重新加载收藏集", "コレクションを再読み込み");
        Translate("clipList.loading", "Loading collections…", "Загружаем коллекции…", "Sammlungen werden geladen…", "Chargement des collections…", "正在加载收藏集…", "コレクションを読み込んでいます…");
        Translate("clipList.saving", "Saving changes…", "Сохраняем изменения…", "Änderungen werden gespeichert…", "Enregistrement des modifications…", "正在保存更改…", "変更を保存しています…");
        Translate("clipList.closing", "Finishing the current operation…", "Завершаем текущую операцию…", "Der laufende Vorgang wird beendet…", "Finalisation de l’opération en cours…", "正在结束当前操作…", "現在の処理を終了しています…");
        Translate("clipList.loadError", "The collections could not be loaded.", "Не удалось загрузить коллекции.", "Die Sammlungen konnten nicht geladen werden.", "Impossible de charger les collections.", "无法加载收藏集。", "コレクションを読み込めませんでした。");
        Translate("clipList.saveError", "The collection change could not be saved.", "Не удалось сохранить изменение коллекции.", "Die Änderung an der Sammlung konnte nicht gespeichert werden.", "Impossible d’enregistrer la modification de la collection.", "无法保存对收藏集的更改。", "コレクションへの変更を保存できませんでした。");
        Translate("clipList.conflict", "The collections changed. Reload them and review your selection.", "Коллекции изменились. Загрузите их снова и проверьте выбор.", "Die Sammlungen wurden geändert. Laden Sie sie neu und prüfen Sie Ihre Auswahl.", "Les collections ont changé. Rechargez-les et vérifiez votre sélection.", "收藏集已更改。请重新加载并检查所选收藏集。", "コレクションが変更されました。再読み込みして選択内容を確認してください。");
        Translate("clipList.invalid", "This change is invalid. Check the collection name and try again.", "Не удалось применить изменение. Проверьте название коллекции и повторите попытку.", "Diese Änderung ist ungültig. Prüfen Sie den Sammlungsnamen und versuchen Sie es erneut.", "Cette modification est invalide. Vérifiez le nom de la collection et réessayez.", "此更改无效。请检查收藏集名称后重试。", "この変更は無効です。コレクション名を確認してもう一度お試しください。");
        Translate("clipList.full", "The collection limit has been reached.", "Достигнут лимит хранения коллекций.", "Das Speicherlimit für Sammlungen ist erreicht.", "La limite de stockage des collections est atteinte.", "已达到收藏集存储上限。", "コレクションの保存上限に達しました。");
        Translate("clipList.duplicate", "A collection with this name already exists.", "Коллекция с таким названием уже есть.", "Eine Sammlung mit diesem Namen ist bereits vorhanden.", "Une collection porte déjà ce nom.", "已存在同名收藏集。", "同じ名前のコレクションが既にあります。");
        Translate("clipList.created", "Collection created.", "Коллекция создана.", "Sammlung erstellt.", "Collection créée.", "收藏集已创建。", "コレクションを作成しました。");
        Translate("clipList.renamed", "Collection renamed.", "Коллекция переименована.", "Sammlung umbenannt.", "Collection renommée.", "收藏集已重命名。", "コレクションの名前を変更しました。");
        Translate("clipList.deleted", "Collection deleted.", "Коллекция удалена.", "Sammlung gelöscht.", "Collection supprimée.", "收藏集已删除。", "コレクションを削除しました。");
        Translate("clipList.added", "Card added to the collection.", "Карточка добавлена в коллекцию.", "Karte zur Sammlung hinzugefügt.", "Carte ajoutée à la collection.", "卡片已添加到收藏集。", "カードをコレクションに追加しました。");
        Translate("clipList.removed", "Card removed from the collection.", "Карточка убрана из коллекции.", "Karte aus der Sammlung entfernt.", "Carte retirée de la collection.", "卡片已从收藏集中移除。", "カードをコレクションから外しました。");

        Translate("clipList.queue.title", "Named queues", "Именованные очереди", "Benannte Warteschlangen", "Files d’attente nommées", "命名队列", "名前付きキュー");
        Translate("clipList.queue.new", "New queue", "Новая очередь", "Neue Warteschlange", "Nouvelle file", "新建队列", "新しいキュー");
        Translate("clipList.queue.empty", "Create a named queue to stage cards in paste order.", "Создайте очередь, чтобы собрать карточки в порядке вставки.", "Erstellen Sie eine Warteschlange, um Karten in der gewünschten Einfügereihenfolge abzulegen.", "Créez une file pour organiser les cartes dans l’ordre de collage.", "创建命名队列，按粘贴顺序排列卡片。", "名前付きキューを作成して、カードを貼り付ける順に並べましょう。");
        Translate("clipList.queue.add", "Add card to end", "Добавить карточку в конец", "Karte ans Ende stellen", "Ajouter la carte en fin de file", "将卡片加到队尾", "カードを末尾に追加");
        Translate("clipList.queue.removeSelected", "Remove card from queue", "Убрать карточку из очереди", "Karte aus Warteschlange entfernen", "Retirer la carte de la file", "将卡片移出队列", "カードをキューから外す");
        Translate("clipList.queue.delete", "Delete queue", "Удалить очередь", "Warteschlange löschen", "Supprimer la file", "删除队列", "キューを削除");
        Translate("clipList.queue.name", "Queue name", "Название очереди", "Name der Warteschlange", "Nom de la file", "队列名称", "キュー名");
        Translate("clipList.queue.deleteConfirm",
            "Delete “{0}”? Its cards will stay in your history.",
            "Удалить «{0}»? Карточки останутся в истории.",
            "„{0}“ löschen? Die Karten bleiben im Verlauf.",
            "Supprimer « {0} » ? Les cartes resteront dans votre historique.",
            "删除“{0}”？其中的卡片会保留在历史记录中。",
            "「{0}」を削除しますか？カードは履歴に残ります。");
        Translate("clipList.queue.reload", "Reload queues", "Загрузить очереди снова", "Warteschlangen neu laden", "Recharger les files", "重新加载队列", "キューを再読み込み");
        Translate("clipList.queue.loading", "Loading queues…", "Загружаем очереди…", "Warteschlangen werden geladen…", "Chargement des files…", "正在加载队列…", "キューを読み込んでいます…");
        Translate("clipList.queue.loadError", "The queues could not be loaded.", "Не удалось загрузить очереди.", "Die Warteschlangen konnten nicht geladen werden.", "Impossible de charger les files.", "无法加载队列。", "キューを読み込めませんでした。");
        Translate("clipList.queue.saveError", "The queue change could not be saved.", "Не удалось сохранить изменение очереди.", "Die Änderung an der Warteschlange konnte nicht gespeichert werden.", "Impossible d’enregistrer la modification de la file.", "无法保存对队列的更改。", "キューへの変更を保存できませんでした。");
        Translate("clipList.queue.conflict", "The queues changed. Reload them and review your selection.", "Очереди изменились. Загрузите их снова и проверьте выбор.", "Die Warteschlangen wurden geändert. Laden Sie sie neu und prüfen Sie Ihre Auswahl.", "Les files ont changé. Rechargez-les et vérifiez votre sélection.", "队列已更改。请重新加载并检查所选队列。", "キューが変更されました。再読み込みして選択内容を確認してください。");
        Translate("clipList.queue.invalid", "This change is invalid. Check the queue name and try again.", "Не удалось применить изменение. Проверьте название очереди и повторите попытку.", "Diese Änderung ist ungültig. Prüfen Sie den Namen der Warteschlange und versuchen Sie es erneut.", "Cette modification est invalide. Vérifiez le nom de la file et réessayez.", "此更改无效。请检查队列名称后重试。", "この変更は無効です。キュー名を確認してもう一度お試しください。");
        Translate("clipList.queue.full", "The storage limit for lists has been reached.", "Достигнут общий лимит хранения списков.", "Die Speichergrenze für Listen ist erreicht.", "La limite de stockage des listes est atteinte.", "已达到列表存储上限。", "リストの保存上限に達しました。");
        Translate("clipList.queue.duplicate", "A list with this name already exists.", "Список с таким названием уже есть.", "Eine Liste mit diesem Namen ist bereits vorhanden.", "Une liste porte déjà ce nom.", "已存在同名列表。", "同じ名前のリストが既にあります。");
        Translate("clipList.queue.created", "Queue created.", "Очередь создана.", "Warteschlange erstellt.", "File créée.", "队列已创建。", "キューを作成しました。");
        Translate("clipList.queue.renamed", "Queue renamed.", "Очередь переименована.", "Warteschlange umbenannt.", "File renommée.", "队列已重命名。", "キューの名前を変更しました。");
        Translate("clipList.queue.deleted", "Queue deleted.", "Очередь удалена.", "Warteschlange gelöscht.", "File supprimée.", "队列已删除。", "キューを削除しました。");
        Translate("clipList.queue.added", "Card added to the end of the queue.", "Карточка добавлена в конец очереди.", "Karte ans Ende der Warteschlange gestellt.", "Carte ajoutée en fin de file.", "卡片已加到队尾。", "カードをキューの末尾に追加しました。");
        Translate("clipList.queue.removed", "Card removed from the queue.", "Карточка убрана из очереди.", "Karte aus der Warteschlange entfernt.", "Carte retirée de la file.", "卡片已移出队列。", "カードをキューから外しました。");
    }
}
