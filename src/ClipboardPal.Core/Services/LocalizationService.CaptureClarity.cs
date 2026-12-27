namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers capture toolbar labels and the accessible selected-source status.</summary>
    private static void AddCaptureClarityTranslations()
    {
        Translate("shot.destination.folder", "Folder · {0}", "Папка · {0}", "Ordner · {0}",
            "Dossier · {0}", "文件夹 · {0}", "フォルダー · {0}");
        Translate("shot.destination.pickFile", "Choose a file when saving", "Выбрать файл при сохранении",
            "Datei beim Speichern wählen", "Choisir un fichier à l’enregistrement", "保存时选择文件", "保存時にファイルを選択");
        Translate("shot.record.rate.value", "{0} fps", "{0} кадр/с", "{0} B/s", "{0} i/s", "{0} 帧/秒", "{0} fps");
        Translate("shot.source.active", "Current frame source", "Текущий источник кадра", "Aktuelle Bildquelle",
            "Source actuelle de l’image", "当前画面来源", "現在のフレームの取得元");
    }
}
