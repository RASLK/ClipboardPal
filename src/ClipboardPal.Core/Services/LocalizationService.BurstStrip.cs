namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers filmstrip controls, timing labels and status messages in every supported language.</summary>
    private static void AddBurstStripTranslations()
    {
        Translate("shot.strip.open", "Filmstrip", "Лента", "Filmstreifen", "Pellicule", "帧序列", "フィルムストリップ");
        Translate("shot.strip.title", "Burst filmstrip", "Лента кадров", "Bildserie", "Images de la rafale", "连拍帧序列", "連続キャプチャのフレーム");
        Translate("shot.strip.interrupted",
            "The burst ended early. You can use the frames already captured.",
            "Съёмка завершилась досрочно. Доступны уже снятые кадры.",
            "Die Bildserie wurde vorzeitig beendet. Die bisherigen Bilder sind verfügbar.",
            "La rafale s’est arrêtée plus tôt. Les images déjà capturées sont disponibles.",
            "连拍提前结束，已捕获的帧仍可使用。",
            "連続キャプチャが途中で終了しました。取得済みのフレームを使用できます。");
        Translate("shot.strip.frame", "Frame {0} of {1} · {2}", "Кадр {0} из {1} · {2}", "Bild {0} von {1} · {2}",
            "Image {0} sur {1} · {2}", "第 {0} 帧，共 {1} 帧 · {2}", "{1} 枚中 {0} 枚目 · {2}");
        Translate("shot.strip.keys", "← → Browse · Home / End", "← → Листать · Home / End", "← → Blättern · Pos1 / Ende",
            "← → Parcourir · Début / Fin", "← → 浏览 · Home / End", "← → 移動 · Home / End");
        Translate("shot.strip.range",
            "Clip · {0}–{1} · {2} frames · {3:0.00} s",
            "Фрагмент · кадры {0}–{1} ({2}) · {3:0.00} с",
            "Ausschnitt · {0}–{1} · {2} Bilder · {3:0.00} s",
            "Extrait · {0}–{1} · {2} images · {3:0.00} s",
            "片段 · {0}–{1} · {2} 帧 · {3:0.00} 秒",
            "クリップ · {0}～{1} · {2} 枚 · {3:0.00} 秒");
        Translate("shot.strip.oneFrame", "A clip needs at least two frames.", "Для фрагмента нужны хотя бы два кадра.",
            "Für einen Ausschnitt sind mindestens zwei Bilder nötig.", "Un extrait nécessite au moins deux images.",
            "导出片段至少需要两帧。", "クリップの書き出しには 2 枚以上のフレームが必要です。");
        Translate("shot.strip.start", "Start here", "Начало здесь", "Hier beginnen", "Démarrer ici", "从此帧开始", "ここから開始");
        Translate("shot.strip.end", "End here", "Конец здесь", "Hier enden", "Terminer ici", "到此帧结束", "ここで終了");
        Translate("shot.strip.reset", "Full range", "Вся серия", "Ganze Serie", "Rafale entière", "整个序列", "全範囲");
        Translate("shot.strip.current", "Current frame", "Текущий кадр", "Aktuelles Bild", "Image affichée", "当前帧", "表示中のフレーム");
        Translate("shot.strip.inRange", "Included in clip", "Входит во фрагмент", "Im Ausschnitt", "Incluse dans l’extrait",
            "已包含在片段中", "クリップに含まれるフレーム");
        Translate("shot.strip.currentInRange", "Current frame, included in clip", "Текущий кадр входит во фрагмент",
            "Aktuelles Bild im Ausschnitt", "Image affichée, incluse dans l’extrait", "当前帧已包含在片段中",
            "表示中のフレームはクリップに含まれます");
        Translate("shot.strip.mp4Unavailable", "MP4 requires a local ffmpeg encoder.", "Для MP4 нужен локальный ffmpeg.",
            "MP4 benötigt einen lokalen ffmpeg-Encoder.", "Le MP4 nécessite un encodeur ffmpeg local.",
            "MP4 需要本地 ffmpeg 编码器。", "MP4 にはローカルの ffmpeg エンコーダーが必要です。");
        Translate("shot.strip.quality", "Quality", "Качество", "Qualität", "Qualité", "质量", "画質");
        Translate("shot.strip.use", "Use frame", "Выбрать кадр", "Bild verwenden", "Utiliser l’image", "使用此帧", "フレームを使用");
        Translate("shot.strip.save", "Save {0}…", "Сохранить {0}…", "{0} speichern…", "Enregistrer en {0}…", "保存为 {0}…", "{0} で保存…");
        Translate("shot.strip.back", "Back", "Назад", "Zurück", "Retour", "返回", "戻る");
        Translate("shot.strip.loading", "Loading frame…", "Загружаем кадр…", "Bild wird geladen…", "Chargement de l’image…",
            "正在加载帧…", "フレームを読み込み中…");
        Translate("shot.strip.error", "The burst could not be loaded.", "Не удалось загрузить серию.",
            "Die Bildserie konnte nicht geladen werden.", "Impossible de charger la rafale.", "无法加载连拍序列。", "連続キャプチャを読み込めませんでした。");
        Translate("shot.strip.tooLarge",
            "The frame is too large for the filmstrip. Use the slider in the editor to choose a frame.",
            "Слишком большой кадр для ленты. Выберите кадр ползунком в редакторе.",
            "Das Bild ist zu groß für den Filmstreifen. Wählen Sie ein Bild mit dem Schieberegler im Editor.",
            "L’image est trop grande pour la pellicule. Choisissez une image à l’aide du curseur dans l’éditeur.",
            "帧尺寸过大，无法在帧序列中预览。请使用编辑器中的滑块选择帧。",
            "フレームが大きすぎて表示できません。エディターのスライダーでフレームを選択してください。");
        Translate("shot.strip.mp4Size", "This size exceeds the MP4 limit. Choose GIF or WebP.",
            "Размер кадра превышает лимит MP4. Выберите GIF или WebP.",
            "Diese Größe überschreitet das MP4-Limit. Wählen Sie GIF oder WebP.",
            "Cette taille dépasse la limite MP4. Choisissez GIF ou WebP.",
            "画面尺寸超过了 MP4 限制。请选择 GIF 或 WebP。", "MP4 のサイズ上限を超えています。GIF または WebP を選んでください。");
        Translate("shot.strip.stillOnly",
            "These frames are too large to save as a clip. You can still use a single frame.",
            "Кадры слишком большие для записи фрагмента. Можно выбрать отдельный кадр.",
            "Die Bilder sind zu groß für einen Ausschnitt. Ein einzelnes Bild kann weiterhin verwendet werden.",
            "Les images sont trop grandes pour enregistrer un extrait. Vous pouvez utiliser une image seule.",
            "这些帧尺寸过大，无法保存为片段，但仍可使用单帧。",
            "フレームが大きすぎてクリップを保存できません。フレームを 1 枚選んで使えます。");
        Translate("shot.strip.exporting", "Saving clip…", "Сохраняем фрагмент…", "Ausschnitt wird gespeichert…",
            "Enregistrement de l’extrait…", "正在保存片段…", "クリップを保存中…");
        Translate("shot.strip.exportError", "The clip could not be saved. You can try again.",
            "Не удалось сохранить фрагмент. Можно повторить попытку.",
            "Der Ausschnitt konnte nicht gespeichert werden. Versuchen Sie es erneut.",
            "Impossible d’enregistrer l’extrait. Vous pouvez réessayer.", "无法保存片段，可以重试。",
            "クリップを保存できませんでした。もう一度お試しください。");
    }
}
