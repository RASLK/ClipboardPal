namespace ClipboardPal.Core.Services;

public partial class LocalizationService
{
    /// <summary>Explains when another attempt will use the same private crop.</summary>
    private static void AddCaptureRetryTranslations()
    {
        Translate("shot.retry.crop", "This area is frozen. Choose another source to resize it.",
            "Область зафиксирована. Для изменения размера выберите другой источник.",
            "Bereich eingefroren. Zum Ändern der Größe eine andere Quelle wählen.",
            "Zone figée. Changez de source pour la redimensionner.",
            "区域已冻结。请选择其他来源以调整大小。", "範囲は固定されています。サイズを変更するには別のソースを選んでください。");
        Translate("shot.retry.text", "Text not copied. Retry or select regions on this image.",
            "Текст не скопирован. Повторите или выберите «По областям» на этом снимке.",
            "Text nicht kopiert. Erneut versuchen oder Bereiche im Bild auswählen.",
            "Texte non copié. Réessayez ou sélectionnez des zones sur cette image.",
            "未复制文字。请重试或在此图像上选择区域。", "テキストをコピーできませんでした。再試行するか、この画像の範囲を選択してください。");
        Translate("shot.retry.preview", "Preview unavailable. The captured area is still available for saving.",
            "Предпросмотр недоступен. Снятую область можно сохранить повторно.",
            "Vorschau nicht verfügbar. Der erfasste Bereich kann noch gespeichert werden.",
            "Aperçu indisponible. Vous pouvez encore enregistrer la zone capturée.",
            "无法预览。仍可保存已截取的区域。", "プレビューできません。撮影した範囲は引き続き保存できます。");
    }
}
