using Avalonia;
using ClipboardPal.Core.Abstractions;

namespace ClipboardPal;

/// <summary>Recognition state for one region of the source image.</summary>
internal enum OcrRegionStatus
{
    Pending,
    Running,
    Recognized,
    Empty,
    Unavailable,
    Failed,
    TooLong
}

/// <summary>A region and the result for its current pixel bounds.</summary>
/// <param name="Bounds">The region in source image pixels.</param>
/// <param name="Status">The state of recognition for these bounds.</param>
/// <param name="Text">The text of a successful result, including any applied corrections.</param>
internal sealed record OcrRegionEntry(PixelRect Bounds, OcrRegionStatus Status, string? Text = null)
{
    /// <summary>The length of an oversized result whose text was discarded.</summary>
    internal int RejectedTextLength { get; init; }
}

/// <summary>
/// Keeps the ordered regions and their results for one image. The owner calls it serially and
/// discards cancelled recognition results before restarting the same region.
/// </summary>
internal sealed class OcrRegionPlan
{
    internal const int Limit = 8;
    internal const int MinimumSide = 2;
    internal const int TextLimit = 1024 * 1024;
    private const int LongestSeparatorLength = 2;

    private readonly PixelSize _imageSize;
    private readonly List<OcrRegionEntry> _entries = [];

    /// <summary>Creates an empty plan in the coordinate space of the source image.</summary>
    internal OcrRegionPlan(PixelSize imageSize)
    {
        _imageSize = imageSize;
        Entries = _entries.AsReadOnly();
    }

    internal IReadOnlyList<OcrRegionEntry> Entries { get; }
    internal int SelectedIndex { get; private set; } = -1;
    internal bool Ready => _entries.Count > 0 && _entries.All(entry => entry.Status == OcrRegionStatus.Recognized);
    private bool HasRunning => _entries.Any(entry => entry.Status == OcrRegionStatus.Running);

    /// <summary>Reserves room for the longest separator between a new result and each retained result.</summary>
    private int AvailableTextLength(int replacingIndex = -1)
    {
        int available = TextLimit;
        for (int index = 0; index < _entries.Count; index++)
        {
            if (index != replacingIndex && _entries[index].Text is { } accepted)
            {
                available -= accepted.Length + LongestSeparatorLength;
            }
        }
        return Math.Max(0, available);
    }

    /// <summary>Adds and selects a new region when its bounds and the region limit allow it.</summary>
    internal bool Add(PixelRect bounds)
    {
        if (HasRunning || _entries.Count >= Limit || !CanPlace(bounds))
        {
            return false;
        }

        _entries.Add(new OcrRegionEntry(bounds, OcrRegionStatus.Pending));
        SelectedIndex = _entries.Count - 1;
        return true;
    }

    /// <summary>Selects an existing region, including while recognition is running.</summary>
    internal bool Select(int index)
    {
        if (!IsValidIndex(index))
        {
            return false;
        }

        SelectedIndex = index;
        return true;
    }

    /// <summary>Updates the bounds of one region and invalidates its recognition result.</summary>
    internal bool Change(int index, PixelRect bounds)
    {
        if (HasRunning || !IsValidIndex(index) || !CanPlace(bounds))
        {
            return false;
        }

        _entries[index] = new OcrRegionEntry(bounds, OcrRegionStatus.Pending);
        AllowRetriesWithinTextLimit();
        return true;
    }

    /// <summary>Moves the selected region one position and keeps its result with it.</summary>
    internal bool Move(int delta)
    {
        if (HasRunning || delta is not (-1 or 1) || !IsValidIndex(SelectedIndex))
        {
            return false;
        }

        var target = SelectedIndex + delta;
        if (!IsValidIndex(target))
        {
            return false;
        }

        (_entries[SelectedIndex], _entries[target]) = (_entries[target], _entries[SelectedIndex]);
        SelectedIndex = target;
        return true;
    }

    /// <summary>Applies a correction to a successful result while keeping the region and aggregate text limit.</summary>
    internal bool EditText(int index, string text)
    {
        if (HasRunning || !IsValidIndex(index) || _entries[index].Status != OcrRegionStatus.Recognized ||
            text.Length > AvailableTextLength(index) || string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        _entries[index] = _entries[index] with { Text = text };
        AllowRetriesWithinTextLimit();
        return true;
    }

    /// <summary>Removes the selected region and selects the next region or the previous last region.</summary>
    internal bool Remove()
    {
        if (HasRunning || !IsValidIndex(SelectedIndex))
        {
            return false;
        }

        _entries.RemoveAt(SelectedIndex);
        SelectedIndex = Math.Min(SelectedIndex, _entries.Count - 1);
        AllowRetriesWithinTextLimit();
        return true;
    }

    /// <summary>Starts recognition for a pending region or retries a recoverable result.</summary>
    internal bool Start(int index)
    {
        if (HasRunning || !IsValidIndex(index) || _entries[index].Status is not
            (OcrRegionStatus.Pending or OcrRegionStatus.Failed or OcrRegionStatus.Empty or OcrRegionStatus.Unavailable))
        {
            return false;
        }

        _entries[index] = _entries[index] with { Status = OcrRegionStatus.Running };
        return true;
    }

    /// <summary>Accepts the result for the running region and retains only successful, bounded text.</summary>
    internal bool Complete(int index, OcrResult result)
    {
        if (!IsValidIndex(index) || _entries[index].Status != OcrRegionStatus.Running)
        {
            return false;
        }

        var bounds = _entries[index].Bounds;
        if (result.Outcome == OcrOutcome.Success && result.Text is { } text && !string.IsNullOrWhiteSpace(text))
        {
            _entries[index] = text.Length <= AvailableTextLength()
                ? new OcrRegionEntry(bounds, OcrRegionStatus.Recognized, text)
                : new OcrRegionEntry(bounds, OcrRegionStatus.TooLong) { RejectedTextLength = text.Length };
            return true;
        }

        var status = result.Outcome switch
        {
            OcrOutcome.Success or OcrOutcome.NoText => OcrRegionStatus.Empty,
            OcrOutcome.EngineUnavailable => OcrRegionStatus.Unavailable,
            _ => OcrRegionStatus.Failed
        };
        _entries[index] = new OcrRegionEntry(bounds, status);
        return true;
    }

    /// <summary>Returns the running region to pending while preserving every completed result.</summary>
    internal bool CancelRunning()
    {
        var index = _entries.FindIndex(entry => entry.Status == OcrRegionStatus.Running);
        if (index < 0)
        {
            return false;
        }

        _entries[index] = _entries[index] with { Status = OcrRegionStatus.Pending };
        return true;
    }

    /// <summary>Joins successful text in the current region order using an allowed separator.</summary>
    internal string? Combine(string separator)
    {
        return Ready && separator is ("\n" or "\n\n" or "\t" or " ")
            ? string.Join(separator, _entries.Select(entry => entry.Text))
            : null;
    }

    /// <summary>Makes previously oversized regions eligible for an explicit retry when their text would now fit.</summary>
    private void AllowRetriesWithinTextLimit()
    {
        var available = AvailableTextLength();
        for (var index = 0; index < _entries.Count; index++)
        {
            var entry = _entries[index];
            if (entry.Status == OcrRegionStatus.TooLong && entry.RejectedTextLength <= available)
            {
                _entries[index] = new OcrRegionEntry(entry.Bounds, OcrRegionStatus.Pending);
            }
        }
    }

    /// <summary>Checks that the list contains the index.</summary>
    private bool IsValidIndex(int index) => index >= 0 && index < _entries.Count;

    /// <summary>Validates source pixel bounds and rejects an existing region with the same bounds.</summary>
    private bool CanPlace(PixelRect bounds) => bounds.X >= 0 && bounds.Y >= 0 &&
        bounds.Width >= MinimumSide && bounds.Height >= MinimumSide &&
        (long)bounds.X + bounds.Width <= _imageSize.Width &&
        (long)bounds.Y + bounds.Height <= _imageSize.Height &&
        !_entries.Any(entry => entry.Bounds == bounds);
}
