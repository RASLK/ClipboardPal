using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ClipboardPal.Core.Models;

namespace ClipboardPal;

/// <summary>Applies preview styling to a realized card while keeping its text and actions intact.</summary>
internal sealed class ClipContentPanel : Panel
{
    public static readonly DirectProperty<ClipContentPanel, GlyphRole> KindGlyphProperty =
        AvaloniaProperty.RegisterDirect<ClipContentPanel, GlyphRole>(nameof(KindGlyph), panel => panel.KindGlyph);

    public static readonly DirectProperty<ClipContentPanel, IBrush?> SwatchBrushProperty =
        AvaloniaProperty.RegisterDirect<ClipContentPanel, IBrush?>(nameof(SwatchBrush), panel => panel.SwatchBrush);

    private IBrush? _swatchBrush;

    private GlyphRole _kindGlyph = GlyphRole.ClipText;
    public GlyphRole KindGlyph => _kindGlyph;
    public IBrush? SwatchBrush => _swatchBrush;

    /// <summary>Keeps the card container styled as a regular panel.</summary>
    protected override Type StyleKeyOverride => typeof(Panel);

    /// <summary>Reclassifies the current text when its card is rebound.</summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != DataContextProperty)
        {
            return;
        }

        // A replacement may carry exactly the same text but a different payload type.
        var glyph = ClipContentPreview.Classify(DataContext as ClipItem, out var color);
        var isColor = glyph == GlyphRole.ClipColor;
        SetAndRaise(KindGlyphProperty, ref _kindGlyph, glyph);
        Classes.Set("picture", glyph == GlyphRole.ClipImage);
        Classes.Set("link", glyph == GlyphRole.ClipLink);
        Classes.Set("code", glyph == GlyphRole.ClipCode);
        Classes.Set("color", isColor);
        var brush = isColor
            ? _swatchBrush is ImmutableSolidColorBrush current && current.Color == color
                ? current
                : new ImmutableSolidColorBrush(color)
            : null;
        SetAndRaise(SwatchBrushProperty, ref _swatchBrush, brush);
    }
}
