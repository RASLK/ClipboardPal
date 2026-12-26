namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers private draft action labels in all supported languages.</summary>
    static partial void AddTextActionsTranslations()
    {
        Translate("tools.action.menu", "Actions ▾", "Действия ▾", "Aktionen ▾", "Actions ▾", "操作 ▾", "操作 ▾");
        Translate("tools.action.undo", "Undo action", "Отменить действие", "Aktion rückgängig", "Annuler l’action", "撤销操作", "操作を元に戻す");
        Translate("tools.action.group.json", "JSON", "JSON", "JSON", "JSON", "JSON", "JSON");
        Translate("tools.action.group.lines", "Lines", "Строки", "Zeilen", "Lignes", "行", "行");
        Translate("tools.action.group.timestamps", "Timestamps", "Метки времени", "Zeitstempel", "Horodatages", "时间戳", "タイムスタンプ");
        Translate("tools.action.group.url", "Links", "Ссылки", "Links", "Liens", "链接", "リンク");
        Translate("tools.action.group.base64", "Base64", "Base64", "Base64", "Base64", "Base64", "Base64");
        Translate("tools.action.group.path", "File paths", "Пути к файлам", "Dateipfade", "Chemins de fichiers", "文件路径", "ファイルパス");
        Translate("tools.action.group.case", "Naming styles", "Стиль имени", "Namensstile", "Styles de nommage", "命名样式", "命名スタイル");
        Translate("tools.action.FormatJson", "Format JSON", "Форматировать JSON", "JSON formatieren", "Mettre en forme le JSON", "格式化 JSON", "JSON を整形");
        Translate("tools.action.CompactJson", "Compact JSON", "Сжать JSON", "JSON minimieren", "Compacter le JSON", "压缩 JSON", "JSON を圧縮");
        Translate("tools.action.LinesToJson", "Lines → JSON array", "Строки → массив JSON", "Zeilen → JSON-Array", "Lignes → tableau JSON", "行转为 JSON 数组", "行を JSON 配列に変換");
        Translate("tools.action.LinesToSqlIn", "Lines → SQL IN (text)", "Строки → SQL IN (текст)", "Zeilen → SQL IN (Text)", "Lignes → SQL IN (texte)", "行转为 SQL IN（文本）", "行を SQL IN（文字列）に変換");
        Translate("tools.action.SortLines", "Sort lines", "Сортировать строки", "Zeilen sortieren", "Trier les lignes", "排序各行", "行を並べ替え");
        Translate("tools.action.DistinctLines", "Remove duplicate lines", "Удалить повторяющиеся строки", "Doppelte Zeilen entfernen", "Supprimer les lignes en double", "删除重复行", "重複行を削除");
        Translate("tools.action.GenerateUuid", "Insert UUID", "Вставить UUID", "UUID einfügen", "Insérer un UUID", "插入 UUID", "UUID を挿入");
        Translate("tools.action.UnixSecondsToDate", "Unix seconds → UTC date", "Секунды Unix → дата UTC", "Unix-Sekunden → UTC-Datum", "Secondes Unix → date UTC", "Unix 秒转为 UTC 日期", "Unix 秒を UTC 日時に変換");
        Translate("tools.action.UnixMillisecondsToDate", "Unix milliseconds → UTC date", "Миллисекунды Unix → дата UTC", "Unix-Millisekunden → UTC-Datum", "Millisecondes Unix → date UTC", "Unix 毫秒转为 UTC 日期", "Unix ミリ秒を UTC 日時に変換");
        Translate("tools.action.DateToUnixSeconds", "ISO 8601 date → Unix seconds", "Дата ISO 8601 → секунды Unix", "ISO-8601-Datum → Unix-Sekunden", "Date ISO 8601 → secondes Unix", "ISO 8601 日期转为 Unix 秒", "ISO 8601 日時を Unix 秒に変換");
        Translate("tools.action.DateToUnixMilliseconds", "ISO 8601 date → Unix milliseconds", "Дата ISO 8601 → миллисекунды Unix", "ISO-8601-Datum → Unix-Millisekunden", "Date ISO 8601 → millisecondes Unix", "ISO 8601 日期转为 Unix 毫秒", "ISO 8601 日時を Unix ミリ秒に変換");
        Translate("tools.action.HexToRgb", "HEX → RGB", "HEX → RGB", "HEX → RGB", "HEX → RVB", "HEX 转为 RGB", "HEX を RGB に変換");
        Translate("tools.action.RemoveUrlTracking", "Remove link trackers", "Удалить параметры отслеживания", "Tracking-Parameter entfernen", "Supprimer les paramètres de suivi", "移除链接跟踪参数", "リンクの追跡パラメーターを削除");
        Translate("tools.action.UrlEncode", "URL encode", "Кодировать для URL", "URL-kodieren", "Encoder pour une URL", "URL 编码", "URL エンコード");
        Translate("tools.action.UrlDecode", "URL decode", "Декодировать URL", "URL dekodieren", "Décoder l’URL", "URL 解码", "URL デコード");
        Translate("tools.action.CamelCase", "camelCase", "camelCase", "camelCase", "camelCase", "camelCase", "camelCase");
        Translate("tools.action.PascalCase", "PascalCase", "PascalCase", "PascalCase", "PascalCase", "PascalCase", "PascalCase");
        Translate("tools.action.SnakeCase", "snake_case", "snake_case", "snake_case", "snake_case", "snake_case", "snake_case");
        Translate("tools.action.NumberLines", "Number lines", "Нумеровать строки", "Zeilen nummerieren", "Numéroter les lignes", "为各行编号", "行に番号を付ける");
        Translate("tools.action.EncodeBase64", "Text → Base64", "Текст → Base64", "Text → Base64", "Texte → Base64", "文本转 Base64", "テキストを Base64 に変換");
        Translate("tools.action.DecodeBase64", "Base64 → UTF-8 text", "Base64 → текст UTF-8", "Base64 → UTF-8-Text", "Base64 → texte UTF-8", "Base64 转 UTF-8 文本", "Base64 を UTF-8 テキストに変換");
        Translate("tools.action.PathName", "Extract name from path", "Извлечь имя из пути", "Name aus Pfad extrahieren", "Extraire le nom du chemin", "从路径提取名称", "パスから名前を抽出");
        Translate("tools.action.PathDirectory", "Extract parent directory", "Извлечь родительский каталог", "Übergeordneten Ordner extrahieren", "Extraire le dossier parent", "提取父目录", "親フォルダーを抽出");
        Translate("tools.action.PathToFileUrl", "Path → file URL", "Путь → URL file://", "Pfad → Datei-URL", "Chemin → URL de fichier", "路径转 file URL", "パスを file URL に変換");
        Translate("tools.action.FileUrlToPath", "File URL → path", "URL file:// → путь", "Datei-URL → Pfad", "URL de fichier → chemin", "file URL 转路径", "file URL をパスに変換");
        Translate("tools.action.error.base64", "Enter valid standard Base64.", "Введите корректный текст в стандартном Base64.", "Gültigen Standard-Base64 eingeben.", "Saisissez du Base64 standard valide.", "请输入有效的标准 Base64。", "有効な標準 Base64 を入力してください。");
        Translate("tools.action.error.utf8", "The draft cannot be converted to valid UTF-8 text.", "Черновик нельзя преобразовать в корректный текст UTF-8.", "Der Entwurf lässt sich nicht in gültigen UTF-8-Text umwandeln.", "Le brouillon ne peut pas être converti en texte UTF-8 valide.", "无法将草稿转换为有效的 UTF-8 文本。", "下書きを有効な UTF-8 テキストに変換できません。");
        Translate("tools.action.error.base64Size", "Base64 tools support up to 1 MiB of UTF-8 text.", "Преобразования Base64 поддерживают до 1 МиБ текста UTF-8.", "Base64-Werkzeuge unterstützen bis zu 1 MiB UTF-8-Text.", "Les outils Base64 acceptent jusqu’à 1 Mio de texte UTF-8.", "Base64 工具最多支持 1 MiB 的 UTF-8 文本。", "Base64 ツールは最大 1 MiB の UTF-8 テキストに対応します。");
        Translate("tools.action.error.path", "Use a supported absolute path or file URL.", "Укажите поддерживаемый абсолютный путь или URL file://.", "Einen unterstützten absoluten Pfad oder eine Datei-URL eingeben.", "Saisissez un chemin absolu ou une URL de fichier pris en charge.", "请输入受支持的绝对路径或 file URL。", "対応する絶対パスまたは file URL を入力してください。");
        Translate("tools.copy.error.nul", "This text contains a NUL character and would be cut short in the clipboard.", "В тексте есть нулевой символ (NUL), из-за которого текст в буфере обмена обрежется.", "Der Text enthält ein NUL-Zeichen und würde in der Zwischenablage abgeschnitten.", "Ce texte contient un caractère NUL qui le tronquerait dans le presse-papiers.", "文本包含 NUL 字符，复制到剪贴板会导致文本被截断。", "テキストに NUL 文字が含まれているため、クリップボードにコピーすると途中で切れてしまいます。");
        Translate("tools.compare.title", "Compare texts", "Сравнение текстов", "Texte vergleichen", "Comparer les textes", "比较文本", "テキストを比較");
        Translate("tools.compare.mode", "Comparison mode", "Режим сравнения", "Vergleichsmodus", "Mode de comparaison", "比较模式", "比較モード");
        Translate("tools.compare.result", "Differences", "Различия", "Unterschiede", "Différences", "差异", "差分");
        Translate("tools.compare.first", "− First text", "− Первый текст", "− Erster Text", "− Premier texte", "− 第一段文本", "− 1 番目のテキスト");
        Translate("tools.compare.second", "+ Second text", "+ Второй текст", "+ Zweiter Text", "+ Deuxième texte", "+ 第二段文本", "+ 2 番目のテキスト");
        Translate("tools.compare.lines", "Text lines", "Строки текста", "Textzeilen", "Lignes de texte", "文本行", "テキスト行");
        Translate("tools.compare.json", "JSON structure", "Структура JSON", "JSON-Struktur", "Structure JSON", "JSON 结构", "JSON 構造");
        Translate("tools.compare.linesHint", "Line endings are treated alike. Long lines are shortened in the preview.", "Тип перевода строки не учитывается. Длинные строки показаны фрагментами.", "Zeilenenden gelten als gleich. Lange Zeilen werden in der Vorschau gekürzt.", "Les types de fins de ligne sont équivalents. Les lignes longues sont abrégées dans l’aperçu.", "不同的换行格式视为相同。预览会截短长行。", "改行コードの違いは区別しません。長い行はプレビューで省略されます。");
        Translate("tools.compare.jsonHint", "Object key order is ignored. Array items are compared by position. Long paths and values are shortened.", "Порядок ключей объектов не учитывается. Элементы массивов сравниваются по позиции. Длинные пути и значения сокращены.", "Die Schlüsselreihenfolge in Objekten wird ignoriert. Array-Elemente werden nach Position verglichen. Lange Pfade und Werte werden gekürzt.", "L’ordre des clés d’objet est ignoré. Les éléments des tableaux sont comparés par position. Les chemins et valeurs longs sont abrégés.", "忽略对象键的顺序。数组元素按位置比较。长路径和长值会被截短。", "オブジェクトのキーの順序は無視し、配列の要素は位置で比較します。長いパスと値は省略されます。");
        Translate("tools.compare.working", "Comparing…", "Сравнение…", "Vergleich läuft…", "Comparaison en cours…", "正在比较…", "比較中…");
        Translate("tools.compare.cancelled", "Comparison cancelled.", "Сравнение отменено.", "Vergleich abgebrochen.", "Comparaison annulée.", "比较已取消。", "比較をキャンセルしました。");
        Translate("tools.compare.retry", "Compare again", "Сравнить снова", "Erneut vergleichen", "Comparer à nouveau", "重新比较", "再比較");
        Translate("tools.compare.equal", "No differences in this mode.", "В этом режиме различий нет.", "Keine Unterschiede in diesem Modus.", "Aucune différence dans ce mode.", "此模式下无差异。", "このモードでは差分はありません。");
        Translate("tools.compare.different", "Changes found: {0}.", "Найдено изменений: {0}.", "Gefundene Änderungen: {0}.", "Modifications trouvées : {0}.", "发现 {0} 处差异。", "{0} 件の差分が見つかりました。");
        Translate("tools.compare.partial", "Showing the first {0} changes.", "Показаны первые {0} изменений.", "Die ersten {0} Änderungen werden angezeigt.", "Les {0} premières modifications sont affichées.", "显示前 {0} 处差异。", "最初の {0} 件の差分を表示しています。");
        Translate("tools.compare.large", "Each text must have at most {0:N0} characters.", "Лимит на каждый текст — {0:N0} символов.", "Jeder Text darf höchstens {0:N0} Zeichen enthalten.", "Chaque texte est limité à {0:N0} caractères.", "每段文本最多可包含 {0:N0} 个字符。", "各テキストは {0:N0} 文字以内である必要があります。");
        Translate("tools.compare.complex", "The differing part has too many lines to compare.", "В различающейся части слишком много строк для сравнения.", "Der abweichende Abschnitt enthält zu viele Zeilen für einen Vergleich.", "La partie qui diffère contient trop de lignes pour être comparée.", "不同的部分包含过多行，无法比较。", "異なる部分の行数が多すぎるため比較できません。");
        Translate("tools.compare.invalidFirst", "The first text cannot be parsed as JSON.", "Первый текст не удалось разобрать как JSON.", "Der erste Text lässt sich nicht als JSON lesen.", "Le premier texte ne peut pas être lu comme JSON.", "第一段文本无法解析为 JSON。", "1 番目のテキストを JSON として解析できません。");
        Translate("tools.compare.invalidSecond", "The second text cannot be parsed as JSON.", "Второй текст не удалось разобрать как JSON.", "Der zweite Text lässt sich nicht als JSON lesen.", "Le deuxième texte ne peut pas être lu comme JSON.", "第二段文本无法解析为 JSON。", "2 番目のテキストを JSON として解析できません。");
        Translate("tools.compare.duplicateFirst", "The first JSON text has a duplicate object key.", "В первом JSON есть повторяющийся ключ объекта.", "Der erste JSON-Text enthält einen doppelten Objektschlüssel.", "Le premier texte JSON contient une clé d’objet en double.", "第一段 JSON 文本含有重复的对象键。", "1 番目の JSON に重複するオブジェクトのキーがあります。");
        Translate("tools.compare.duplicateSecond", "The second JSON text has a duplicate object key.", "Во втором JSON есть повторяющийся ключ объекта.", "Der zweite JSON-Text enthält einen doppelten Objektschlüssel.", "Le deuxième texte JSON contient une clé d’objet en double.", "第二段 JSON 文本含有重复的对象键。", "2 番目の JSON に重複するオブジェクトのキーがあります。");
        Translate("tools.compare.exponent", "A JSON number exceeds the supported exponent range.", "Показатель степени одного из чисел JSON выходит за поддерживаемый диапазон.", "Der Exponent einer JSON-Zahl liegt außerhalb des unterstützten Bereichs.", "L’exposant d’un nombre JSON dépasse la plage prise en charge.", "一个 JSON 数字的指数超出支持范围。", "JSON 数値の指数がサポート範囲を超えています。");
    }
}
