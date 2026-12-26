namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers image comparison commands, viewport controls and outcomes in all supported languages.</summary>
    private static void AddImageComparisonTranslations()
    {
        Translate("imageCompare.start", "Compare images", "Сравнить изображения", "Bilder vergleichen", "Comparer les images", "比较图像", "画像を比較");
        Translate("imageCompare.needPair",
            "Use Ctrl/Cmd+click to mark exactly two image cards.",
            "Отметьте ровно две карточки с изображениями с помощью Ctrl/Cmd+клика.",
            "Markieren Sie mit Strg/Cmd+Klick genau zwei Bildkarten.",
            "Sélectionnez exactement deux cartes avec une image par Ctrl/Cmd+clic.",
            "按住 Ctrl/Cmd 单击，标记恰好两张图像卡片。",
            "Ctrl/Cmd+クリックで画像カードをちょうど 2 枚選択してください。");
        Translate("imageCompare.mixed",
            "Remove cards without text from the selection to use text actions.",
            "Снимите отметки с карточек без текста, чтобы использовать действия с текстом.",
            "Heben Sie die Auswahl von Karten ohne Text auf, um Textaktionen zu verwenden.",
            "Désélectionnez les cartes sans texte pour utiliser les actions de texte.",
            "要使用文本操作，请取消标记没有文本的卡片。",
            "テキスト操作を使うには、テキストのないカードの選択を解除してください。");
        Translate("imageCompare.first", "First image", "Первое изображение", "Erstes Bild", "Première image", "第一张图像", "1 枚目の画像");
        Translate("imageCompare.second", "Second image", "Второе изображение", "Zweites Bild", "Deuxième image", "第二张图像", "2 枚目の画像");
        Translate("imageCompare.secondDifference", "Second image · changes", "Второе изображение · различия", "Zweites Bild · Änderungen", "Deuxième image · différences", "第二张图像 · 差异", "2 枚目の画像 · 差分");
        Translate("imageCompare.size", "{0:N0} × {1:N0} px", "{0:N0} × {1:N0} пикс.", "{0:N0} × {1:N0} px", "{0:N0} × {1:N0} px", "{0:N0} × {1:N0} 像素", "{0:N0} × {1:N0} px");
        Translate("imageCompare.working", "Comparing images…", "Сравниваем изображения…", "Bilder werden verglichen…", "Comparaison des images…", "正在比较图像…", "画像を比較中…");
        Translate("imageCompare.equal",
            "Images match. Changed pixels · {0:N0} / {1:N0} ({2})",
            "Изображения совпадают. Изменённые пиксели · {0:N0} из {1:N0} ({2})",
            "Die Bilder stimmen überein. Abweichende Pixel · {0:N0} von {1:N0} ({2})",
            "Images identiques. Pixels différents · {0:N0} sur {1:N0} ({2})",
            "图像相同。差异像素 · {0:N0} / {1:N0}（{2}）",
            "画像は一致しています。差分ピクセル · {0:N0} / {1:N0}（{2}）");
        Translate("imageCompare.different",
            "Changed pixels · {0:N0} / {1:N0} ({2})",
            "Изменённые пиксели · {0:N0} из {1:N0} ({2})",
            "Abweichende Pixel · {0:N0} von {1:N0} ({2})",
            "Pixels différents · {0:N0} sur {1:N0} ({2})",
            "差异像素 · {0:N0} / {1:N0}（{2}）",
            "差分ピクセル · {0:N0} / {1:N0}（{2}）");
        Translate("imageCompare.differentSize",
            "Different image sizes. Pixel comparison requires equal widths and heights.",
            "Размеры изображений различаются. Для сравнения пикселей должны совпадать ширина и высота.",
            "Unterschiedliche Bildgrößen. Für den Pixelvergleich müssen Breite und Höhe übereinstimmen.",
            "Les dimensions des images diffèrent. La comparaison des pixels exige la même largeur et la même hauteur.",
            "图像尺寸不同。宽度和高度相同时才能逐像素比较。",
            "画像のサイズが異なります。ピクセル単位で比較するには幅と高さが一致している必要があります。");
        Translate("imageCompare.format",
            "Choose two still PNG images with up to 8 bits per channel.",
            "Выберите два статичных PNG с глубиной до 8 бит на канал.",
            "Bitte zwei nicht animierte PNG-Bilder mit bis zu 8 Bit pro Kanal auswählen.",
            "Choisissez deux PNG fixes de 8 bits par canal au maximum.",
            "请选择两张每通道不超过 8 位的静态 PNG 图片。",
            "各チャンネルが 8 ビット以下の静止 PNG 画像を 2 枚選んでください。");
        Translate("imageCompare.limit",
            "At least one image exceeds the comparison limit.",
            "Хотя бы одно изображение превышает допустимый размер для сравнения.",
            "Mindestens ein Bild überschreitet die zulässige Größe für den Vergleich.",
            "Au moins une image dépasse la taille maximale pour la comparaison.",
            "至少有一张图像超出比较大小限制。",
            "少なくとも 1 枚の画像が比較できるサイズの上限を超えています。");
        Translate("imageCompare.error",
            "The images could not be compared.",
            "Не удалось сравнить изображения.",
            "Die Bilder konnten nicht verglichen werden.",
            "La comparaison des images a échoué.",
            "无法比较图像。",
            "画像を比較できませんでした。");
        Translate("imageCompare.unavailable",
            "At least one of the selected images is no longer available.",
            "Хотя бы одно из выбранных изображений недоступно.",
            "Mindestens eines der ausgewählten Bilder ist nicht mehr verfügbar.",
            "Au moins une des images sélectionnées n’est plus disponible.",
            "至少有一张选中的图像已不可用。",
            "選択した画像の少なくとも 1 枚が利用できなくなりました。");
        Translate("imageCompare.timeout",
            "The comparison took too long and was cancelled.",
            "Сравнение отменено по истечении времени ожидания.",
            "Der Vergleich dauerte zu lange und wurde abgebrochen.",
            "La comparaison a été annulée car le délai a été dépassé.",
            "比较超时，已取消。",
            "処理が時間内に終わらなかったため比較を中止しました。");
        Translate("imageCompare.reduced",
            "Large images are shown as reduced previews. The dimensions are from the originals.",
            "Крупные изображения показаны в уменьшенном виде. Указаны размеры оригиналов.",
            "Große Bilder werden als verkleinerte Vorschau angezeigt. Die Maße beziehen sich auf die Originale.",
            "Les grandes images sont affichées en aperçu réduit. Les dimensions indiquées sont celles des originaux.",
            "较大的图像会缩小显示。所列尺寸为原图尺寸。",
            "大きな画像は縮小プレビューで表示します。寸法は元画像のものです。");
        Translate("imageCompare.fit", "Fit", "Вписать", "Einpassen", "Ajuster", "适应窗口", "画面に合わせる");
        Translate("imageCompare.center", "Center", "Центрировать", "Zentrieren", "Centrer", "居中", "中央に戻す");
        Translate("imageCompare.zoom", "Magnification relative to Fit", "Масштаб относительно вписанного вида", "Vergrößerung relativ zur eingepassten Ansicht", "Grossissement par rapport à la vue ajustée", "相对于适应窗口的缩放倍数", "画面に合わせた状態を基準とする倍率");
        Translate("imageCompare.zoomIn", "Zoom in", "Увеличить", "Vergrößern", "Agrandir", "放大", "拡大");
        Translate("imageCompare.zoomOut", "Zoom out", "Уменьшить", "Verkleinern", "Réduire", "缩小", "縮小");
        Translate("imageCompare.difference", "Difference map", "Карта отличий", "Differenzkarte", "Carte des différences", "差异图", "差分マップ");
        Translate("imageCompare.legend",
            "Yellow marks changes. On a reduced map, the ring locates the first change.",
            "Жёлтым отмечены изменения. Кольцо указывает на первое отличие на уменьшенной карте.",
            "Gelb markiert Änderungen. Auf der verkleinerten Karte zeigt der Ring die erste Änderung.",
            "Le jaune signale les différences. Sur la carte réduite, le cercle repère la première.",
            "黄色标出差异。缩小显示时，圆圈标出第一处差异。",
            "黄色は差分を示します。縮小表示では、最初の差分を円で示します。");
        Translate("imageCompare.gestures",
            "Views are linked. Scroll or press +/− to zoom. Drag or use the arrow keys to pan.",
            "Виды связаны. Колесо мыши и +/− меняют масштаб. Перетаскивание и стрелки сдвигают изображения.",
            "Die Ansichten sind gekoppelt. Zoomen Sie per Mausrad oder +/−. Verschieben Sie per Ziehen oder Pfeiltasten.",
            "Les vues sont liées. Zoomez avec la molette ou +/−. Déplacez l’image en la faisant glisser ou avec les flèches.",
            "两侧视图同步。滚动滚轮或按 +/− 缩放，拖动或按方向键平移。",
            "左右の表示は連動します。ホイールまたは +/− で拡大縮小し、ドラッグまたは矢印キーで移動します。");
    }
}
