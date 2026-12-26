namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers saved collection labels and storage feedback in all supported languages.</summary>
    static partial void AddSavedSearchTranslations()
    {
        Translate("savedSearch.title", "Smart collections", "Умные коллекции", "Intelligente Sammlungen", "Collections intelligentes", "智能收藏", "スマートコレクション");
        Translate("savedSearch.library", "Saved collections", "Сохранённые коллекции", "Gespeicherte Sammlungen", "Collections enregistrées", "已保存的收藏", "保存済みコレクション");
        Translate("savedSearch.current", "Current search", "Текущий поиск", "Aktuelle Suche", "Recherche actuelle", "当前搜索", "現在の検索");
        Translate("savedSearch.name", "Collection name", "Название коллекции", "Sammlungsname", "Nom de la collection", "收藏名称", "コレクション名");
        Translate("savedSearch.privacy", "Saving stores the name and conditions in this profile. Matching cards are found when you apply the collection.",
            "В профиле сохраняются название и условия. Подходящие карточки находятся при применении коллекции.",
            "Der Name und die Bedingungen werden im Profil gespeichert. Passende Karten werden beim Anwenden der Sammlung gesucht.",
            "Le nom et les conditions sont enregistrés dans ce profil. Les cartes correspondantes sont recherchées à l’application de la collection.",
            "保存时会将名称和条件写入此配置。应用收藏时会查找匹配的卡片。",
            "名前と条件がこのプロファイルに保存されます。該当するカードはコレクションを適用したときに検索されます。");
        Translate("savedSearch.choose", "Choose a collection", "Выберите коллекцию", "Sammlung auswählen", "Choisir une collection", "选择收藏", "コレクションを選択");
        Translate("savedSearch.apply", "Apply", "Применить", "Anwenden", "Appliquer", "应用", "適用");
        Translate("savedSearch.save", "Save current search", "Сохранить текущий поиск", "Aktuelle Suche speichern", "Enregistrer la recherche actuelle", "保存当前搜索", "現在の検索を保存");
        Translate("savedSearch.space", "Space", "Вкладка", "Bereich", "Espace", "空间", "タブ");
        Translate("savedSearch.query", "Query", "Запрос", "Suchtext", "Requête", "查询", "検索語");
        Translate("savedSearch.regex", "Regular expression", "Регулярное выражение", "Regulärer Ausdruck", "Expression régulière", "正则表达式", "正規表現");
        Translate("savedSearch.case", "Match case", "С учётом регистра", "Groß-/Kleinschreibung beachten", "Respecter la casse", "区分大小写", "大文字と小文字を区別");
        Translate("savedSearch.ignoreCase", "Ignore case", "Без учёта регистра", "Groß-/Kleinschreibung ignorieren", "Ignorer la casse", "忽略大小写", "大文字と小文字を区別しない");
        Translate("savedSearch.noConditions", "Set a query or filter before saving.", "Задайте запрос или фильтр перед сохранением.", "Geben Sie vor dem Speichern einen Suchtext oder Filter an.", "Définissez une requête ou un filtre avant d’enregistrer.", "保存前请设置查询或筛选条件。", "保存するには検索語またはフィルターを設定してください。");
        Translate("savedSearch.empty", "No saved collections yet.", "Сохранённых коллекций пока нет.", "Noch keine gespeicherten Sammlungen.", "Aucune collection enregistrée pour le moment.", "还没有保存的收藏。", "保存済みのコレクションはありません。");
        Translate("savedSearch.working", "Opening the collection library…", "Работаем с коллекциями…", "Sammlungen werden verarbeitet…", "Traitement des collections…", "正在处理收藏…", "コレクションを処理しています…");
        Translate("savedSearch.saved", "Collection saved.", "Коллекция сохранена.", "Sammlung gespeichert.", "Collection enregistrée.", "已保存收藏。", "コレクションを保存しました。");
        Translate("savedSearch.deleted", "Collection removed.", "Коллекция удалена.", "Sammlung gelöscht.", "Collection supprimée.", "已移除收藏。", "コレクションを削除しました。");
        Translate("savedSearch.deleteConfirm", "Remove the collection “{0}”? The matching cards will stay in their spaces.",
            "Удалить коллекцию «{0}»? Подходящие карточки останутся на своих вкладках.",
            "Sammlung „{0}“ löschen? Die passenden Karten bleiben in ihren Bereichen.",
            "Supprimer la collection « {0} » ? Les cartes correspondantes resteront dans leurs espaces.",
            "要移除收藏“{0}”吗？匹配的卡片将保留在原有空间中。", "コレクション「{0}」を削除しますか？該当するカードは各タブに残ります。");
        Translate("savedSearch.unavailable", "The collection library could not be read or changed.", "Не удалось прочитать или изменить коллекции.", "Die Sammlungen konnten nicht gelesen oder geändert werden.", "Impossible de lire ou de modifier les collections.", "无法读取或更改收藏。", "コレクションを読み込めないか、変更できませんでした。");
        Translate("savedSearch.conflict", "The library has changed. Reopen this window before trying again.", "Список коллекций изменился. Откройте окно заново.", "Die Sammlungen wurden geändert. Öffnen Sie das Fenster erneut.", "Les collections ont changé. Rouvrez cette fenêtre avant de réessayer.", "收藏已更改。请重新打开此窗口后再试。", "コレクションが変更されました。このウィンドウを開き直してください。");
        Translate("savedSearch.duplicate", "A collection already uses this name.", "Коллекция с таким названием уже есть.", "Der Name wird bereits von einer Sammlung verwendet.", "Une collection porte déjà ce nom.", "已有同名收藏。", "同じ名前のコレクションが既にあります。");
        Translate("savedSearch.invalid", "Check the collection name and search conditions.", "Проверьте название и условия поиска.", "Überprüfen Sie den Namen und die Suchbedingungen.", "Vérifiez le nom et les conditions de recherche.", "请检查收藏名称和搜索条件。", "コレクション名と検索条件を確認してください。");
        Translate("savedSearch.full", "The collection library is full.", "Достигнут лимит сохранённых коллекций.", "Die Sammlungsliste ist voll.", "La bibliothèque de collections est pleine.", "收藏库已满。", "コレクションの保存上限に達しました。");
    }
}
