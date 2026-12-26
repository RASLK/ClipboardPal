using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal;

/// <summary>Draws precomputed search highlights under the text in a clip field.</summary>
public sealed class SearchHitTextBlock : TextBlock
{
    public static readonly StyledProperty<SearchHighlights?> HighlightsProperty =
        AvaloniaProperty.Register<SearchHitTextBlock, SearchHighlights?>(nameof(Highlights));

    public static readonly StyledProperty<ClipItem?> HighlightClipProperty =
        AvaloniaProperty.Register<SearchHitTextBlock, ClipItem?>(nameof(HighlightClip));

    public static readonly StyledProperty<SearchHighlightField> FieldProperty =
        AvaloniaProperty.Register<SearchHitTextBlock, SearchHighlightField>(nameof(Field));

    public static readonly StyledProperty<IBrush?> HitBrushProperty =
        AvaloniaProperty.Register<SearchHitTextBlock, IBrush?>(nameof(HitBrush));

    /// <summary>Redraws the highlight layer when a binding or the theme brush changes.</summary>
    static SearchHitTextBlock() => AffectsRender<SearchHitTextBlock>(
        HighlightsProperty, HighlightClipProperty, FieldProperty, HitBrushProperty);

    public SearchHighlights? Highlights
    {
        get => GetValue(HighlightsProperty);
        set => SetValue(HighlightsProperty, value);
    }

    public ClipItem? HighlightClip
    {
        get => GetValue(HighlightClipProperty);
        set => SetValue(HighlightClipProperty, value);
    }

    public SearchHighlightField Field
    {
        get => GetValue(FieldProperty);
        set => SetValue(FieldProperty, value);
    }

    public IBrush? HitBrush
    {
        get => GetValue(HitBrushProperty);
        set => SetValue(HitBrushProperty, value);
    }

    /// <summary>Uses the regular text block styles, including selectors with classes.</summary>
    protected override Type StyleKeyOverride => typeof(TextBlock);

    /// <summary>Draws highlights between the standard background and the text.</summary>
    protected override void RenderTextLayout(DrawingContext context, Point origin)
    {
        if (HitBrush is { } brush && HighlightClip is { } clip && Text is { Length: > 0 } text &&
            Highlights?.For(clip, Field, text) is { Count: > 0 } ranges)
        {
            DrawHighlights(context, origin, brush, text, ranges);
        }

        base.RenderTextLayout(context, origin);
    }

    /// <summary>Follows the arranged layout in visual order and confines highlights to the content box.</summary>
    private void DrawHighlights(
        DrawingContext context, Point origin, IBrush brush, string text, IReadOnlyList<SearchHighlightRange> ranges)
    {
        var scale = LayoutHelper.GetLayoutScale(this);
        var padding = LayoutHelper.RoundLayoutThickness(Padding, scale, scale);
        var bounds = new Rect(Bounds.Size);
        var content = bounds.Intersect(bounds.Deflate(padding));
        if (content.Width <= 0 || content.Height <= 0)
        {
            return;
        }

        using var opacity = context.PushOpacity(0.23);
        var top = origin.Y;
        foreach (var line in TextLayout.TextLines)
        {
            if (top >= content.Bottom)
            {
                break;
            }

            if (top + line.Height > content.Top)
            {
                var left = origin.X + line.Start;
                foreach (var run in line.TextRuns)
                {
                    if (run is not DrawableTextRun drawable)
                    {
                        continue;
                    }

                    // Avalonia shapes the plain text from slices of Text and shapes ellipses separately.
                    // A slice supplies the original offset even when trimming has removed other runs.
                    if (run is ShapedTextRun shaped &&
                        MemoryMarshal.TryGetString(shaped.Text, out var source, out var start, out var length) &&
                        source is not null && source == text)
                    {
                        // Equal replacement strings can reuse the previous layout. Compare their contents once.
                        text = source;
                        var end = Math.Min(start + length, line.FirstTextSourceIndex + line.Length - line.NewLineLength);
                        DrawRunHighlights(context, brush, shaped.GlyphRun, new Point(left, top), line.Height,
                            start, end, ranges, content);
                    }

                    left += drawable.Size.Width;
                }
            }

            top += line.Height;
        }
    }

    /// <summary>Maps intersecting ranges to cluster bounds in either text direction.</summary>
    private static void DrawRunHighlights(
        DrawingContext context, IBrush brush, GlyphRun glyphs, Point origin, double lineHeight,
        int runStart, int runEnd, IReadOnlyList<SearchHighlightRange> ranges, Rect content)
    {
        if (glyphs.GlyphInfos.Count == 0)
        {
            return;
        }

        var firstCluster = glyphs.Metrics.FirstCluster;
        foreach (var range in ranges)
        {
            if (range.Start < 0 || range.Length <= 0)
            {
                continue;
            }

            var start = Math.Max(range.Start, runStart);
            var end = (int)Math.Min((long)range.Start + range.Length, runEnd);
            if (start >= end)
            {
                continue;
            }

            var first = glyphs.FindNearestCharacterHit(firstCluster + (start - runStart), out _);
            var last = glyphs.FindNearestCharacterHit(firstCluster + (end - runStart - 1), out _);
            var from = glyphs.GetDistanceFromCharacterHit(new CharacterHit(first.FirstCharacterIndex));
            var to = glyphs.GetDistanceFromCharacterHit(new CharacterHit(last.FirstCharacterIndex + last.TrailingLength));
            var rect = new Rect(origin.X + Math.Min(from, to), origin.Y, Math.Abs(to - from), lineHeight)
                .Intersect(content);
            if (rect.Width > 0 && rect.Height > 0)
            {
                context.FillRectangle(brush, rect);
            }
        }
    }
}
