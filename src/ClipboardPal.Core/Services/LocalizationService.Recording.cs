namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers the recording source, rate presets, codec status and playback controls.</summary>
    private static void AddRecordingTranslations()
    {
        Translate("shot.record.source", "Live selection · Up to {0} fps · No audio",
            "Область экрана · До {0} кадр/с · Без звука", "Live-Auswahl · Bis zu {0} Bilder/s · Ohne Ton",
            "Zone en direct · Jusqu’à {0} i/s · Sans son", "实时选区 · 最高 {0} 帧/秒 · 无声", "選択範囲のライブ映像 · 最大 {0} fps · 音声なし");
        Translate("shot.record.rate", "Frame rate", "Частота кадров", "Bildrate", "Fréquence d’images", "帧率", "フレームレート");
        Translate("shot.record.rate.compact", "5 fps · Compact", "5 кадр/с · Компактная", "5 B/s · Kompakt",
            "5 i/s · Compacte", "5 帧/秒 · 紧凑", "5 fps · 軽量");
        Translate("shot.record.rate.standard", "10 fps · Standard", "10 кадр/с · Обычная", "10 B/s · Standard",
            "10 i/s · Standard", "10 帧/秒 · 标准", "10 fps · 標準");
        Translate("shot.record.rate.smooth", "15 fps · Smooth", "15 кадр/с · Плавная", "15 B/s · Flüssig",
            "15 i/s · Fluide", "15 帧/秒 · 流畅", "15 fps · なめらか");
        Translate("shot.record.codec.configured", "MP4 · Local FFmpeg configured", "MP4 · Локальный FFmpeg настроен",
            "MP4 · Lokales FFmpeg eingerichtet", "MP4 · FFmpeg local configuré", "MP4 · 已配置本地 FFmpeg", "MP4 · ローカル FFmpeg を設定済み");
        Translate("shot.record.codec.unconfigured", "MP4 · FFmpeg required", "MP4 · Нужен FFmpeg",
            "MP4 · FFmpeg erforderlich", "MP4 · FFmpeg requis", "MP4 · 需要 FFmpeg", "MP4 · FFmpeg が必要");
        Translate("shot.record.destination.once", "Choose where to save this clip", "Выбрать место для этой записи",
            "Speicherort für diesen Clip wählen", "Choisir où enregistrer ce clip", "选择此片段的保存位置", "この動画の保存先を選ぶ");
        Translate("shot.record.pause", "Pause recording", "Приостановить запись", "Aufnahme pausieren",
            "Mettre l’enregistrement en pause", "暂停录制", "録画を一時停止");
        Translate("shot.record.resume", "Resume recording", "Продолжить запись", "Aufnahme fortsetzen",
            "Reprendre l’enregistrement", "继续录制", "録画を再開");
        Translate("shot.record.paused", "Paused", "Пауза", "Pausiert", "En pause", "已暂停", "一時停止中");
        Translate("shot.record.keys", "Pause or resume {0} · Stop {1} · Discard {2}",
            "Пауза или продолжение {0} · Стоп {1} · Отмена {2}",
            "Pause oder Fortsetzen {0} · Stopp {1} · Verwerfen {2}",
            "Pause ou reprise {0} · Arrêt {1} · Annulation {2}",
            "暂停或继续 {0} · 停止 {1} · 放弃 {2}", "一時停止または再開 {0} · 停止 {1} · 破棄 {2}");
        Translate("shot.record.keys.fn", "Hold Fn if the top row uses media keys.",
            "Удерживайте Fn, если верхний ряд управляет звуком и воспроизведением.",
            "Bei Medientasten in der oberen Reihe zusätzlich Fn halten.",
            "Maintenez Fn si la rangée du haut contrôle les fonctions multimédias.",
            "如果顶行是媒体键，请同时按住 Fn。", "上段がメディアキーの場合は Fn も押してください。");
        Translate("shot.record.controlsRequired", "Global shortcuts are unavailable. Select a smaller area to leave room for recording controls.",
            "Глобальные клавиши недоступны. Уменьшите область, чтобы оставить место для кнопок записи.",
            "Globale Tastenkürzel sind nicht verfügbar. Verkleinern Sie den Bereich, damit Platz für die Aufnahmebedienung bleibt.",
            "Les raccourcis globaux sont indisponibles. Réduisez la zone pour laisser de la place aux commandes.",
            "全局快捷键不可用。请缩小选区，为录制控件留出空间。",
            "グローバルショートカットが使えません。範囲を縮小して録画操作のスペースを確保してください。");
        Translate("shot.record.privateWindow", "Minimize or close the other ClipboardPal window, then try again.",
            "Сверните или закройте другое окно ClipboardPal и повторите попытку.",
            "Minimieren oder schließen Sie das andere ClipboardPal-Fenster, und versuchen Sie es erneut.",
            "Réduisez ou fermez l’autre fenêtre de ClipboardPal, puis réessayez.",
            "请最小化或关闭另一个 ClipboardPal 窗口，然后重试。", "ClipboardPal の別のウィンドウを最小化するか閉じてから、もう一度お試しください。");
    }
}
