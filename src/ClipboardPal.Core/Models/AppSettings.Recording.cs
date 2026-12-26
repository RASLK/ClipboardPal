namespace ClipboardPal.Core.Models;

public sealed partial class AppSettings
{
    public const int DefaultRecordingFramesPerSecond = 5;

    private int _recordingFramesPerSecond = DefaultRecordingFramesPerSecond;

    /// <summary>Remembers the last capture rate. Older profiles use the original five-frame cadence.</summary>
    public int RecordingFramesPerSecond
    {
        get => _recordingFramesPerSecond;
        set => SetProperty(ref _recordingFramesPerSecond, NormalizeRecordingRate(value));
    }

    /// <summary>Accepts only the supported recording presets.</summary>
    public static int NormalizeRecordingRate(int framesPerSecond) => framesPerSecond switch
    {
        10 => 10,
        15 => 15,
        _ => DefaultRecordingFramesPerSecond
    };
}
