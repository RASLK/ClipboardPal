using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using ClipboardPal.Core.Models;

namespace ClipboardPal;

internal enum GlyphRole
{
    Emblem, System, Light, Dark, Winter, Dusk, Search, Save, Copy, Ocr, Settings, Camera, Panel,
    History, Privacy, Pin, Filters, Options, Text, View, Edit, Delete, Queue, Record, ClipText, ClipLink, ClipImage,
    Graphite, Nordic, Aurora, Forest, Paper, Midnight, Autumn, ClipCode, ClipColor
}

/// <summary>Draws a semantic command at 24 design units. Only the artwork changes, never the button's hit area.</summary>
internal sealed partial class ThemeGlyph : TemplatedControl
{
    internal static readonly Geometry Snow = Geometry.Parse(
        "M12 2V22 M3.34 7L20.66 17 M3.34 17L20.66 7 M9 4L12 7 15 4 M9 20L12 17 15 20 " +
        "M4 10L7.67 9.5 6.5 6 M17.5 18L16.33 14.5 20 14 M4 14L7.67 14.5 6.5 18 M17.5 6L16.33 9.5 20 10");
    private static readonly Geometry Star = Geometry.Parse(
        "M11 3 Q12 11 20 12 Q12 13 11 21 Q10 13 2 12 Q10 11 11 3Z M19 2V7 M16.5 4.5H21.5");
    private static readonly Geometry Crystal = Geometry.Parse("M2 9L7 3H17L22 9 12 21Z M2 9H22 M7 3L12 9 17 3 M12 9V21");
    private static readonly Geometry Sun = Geometry.Parse(
        "M12 6.5A5.5 5.5 0 1 1 12 17.5A5.5 5.5 0 1 1 12 6.5 M12 1V3 M12 21V23 M1 12H3 M21 12H23 " +
        "M4 4L5.5 5.5 M18.5 18.5L20 20 M4 20L5.5 18.5 M18.5 5.5L20 4");
    private static readonly Geometry[] SaveShapes =
    [
        Geometry.Parse("M12 2V14 M7 9L12 14L17 9 M3 14V19L6 22H18L21 19V14 M9 18H15"),
        Geometry.Parse("M12 3V15 M7 10L12 15L17 10 M3 15V17Q3 21 7 21H17Q21 21 21 17V15"),
        Geometry.Parse("M12 2V15 M7 10L12 15L17 10 M3 16V21H21V16 M5 4V10 M2.4 5.5L7.6 8.5 M2.4 8.5L7.6 5.5"),
        Geometry.Parse("M10 3V15 M5 10L10 15L15 10 M2 16V18Q2 21 5 21H18Q21 21 21 18V16 M18.5 2L19.5 5.5L23 6.5L19.5 7.5L18.5 11L17.5 7.5L14 6.5L17.5 5.5Z")
    ];
    private static readonly Geometry[] CopyShapes =
    [
        Geometry.Parse("M14 3H5L2 6V16 M8 8H18L21 11V21H8Z M12 13H17 M12 17H15"),
        Geometry.Parse("M15 3H6Q3 3 3 6V15 M11 8H18Q21 8 21 11V18Q21 21 18 21H11Q8 21 8 18V11Q8 8 11 8Z"),
        Geometry.Parse("M14 2H4L2 4V15 M8 8H19L21 10V19L19 21H10L8 19Z M14.5 11V18 M11.5 13L17.5 16 M11.5 16L17.5 13"),
        Geometry.Parse("M13 3H5Q3 3 3 5V15 M17 9H9V21H21V12 M19 2V8 M16 5H22")
    ];
    private static readonly Geometry[] SearchShapes =
    [
        Geometry.Parse("M6 3H14L18 7V14L14 18H6L2 14V7Z M16 16L22 22"),
        Geometry.Parse("M10 2A8 8 0 1 0 10 18A8 8 0 1 0 10 2 M16 16L22 22 M6 10Q6 6 10 6"),
        Geometry.Parse("M10 2A8 8 0 1 0 10 18A8 8 0 1 0 10 2 M16 16L22 22 M10 6V14 M6.5 8L13.5 12 M6.5 12L13.5 8"),
        Geometry.Parse("M10 2A8 8 0 1 0 18 10 M16 16L22 22 M17 1L18.5 5.5L23 7L18.5 8.5L17 13L15.5 8.5L11 7L15.5 5.5Z")
    ];
    private static readonly Dictionary<GlyphRole, Geometry> Commands = new()
    {
        [GlyphRole.System] = Geometry.Parse("M3 4H21V17H3Z M12 17V21 M7 21H17 M12 7V14 M12 7A3.5 3.5 0 1 1 12 14"),
        [GlyphRole.Settings] = Geometry.Parse("M3 6H7 M11 6H21 M3 12H13 M17 12H21 M3 18H7 M11 18H21 M9 4V8 M15 10V14 M9 16V20"),
        [GlyphRole.Camera] = Geometry.Parse("M3 7H7L9 4H15L17 7H21V20H3Z M12 9A4 4 0 1 0 12 17A4 4 0 1 0 12 9"),
        [GlyphRole.Ocr] = Geometry.Parse("M2 8V3H7 M17 3H22V8 M22 16V21H17 M7 21H2V16 M7 8H17 M12 8V17 M10 17H14"),
        [GlyphRole.Panel] = Geometry.Parse("M3 4H21V20H3Z M3 14H21 M8 14V20 M14 14V20"),
        [GlyphRole.History] = Geometry.Parse("M3 5V10H8 M3 10A9 9 0 1 1 4 17 M12 7V12L16 14"),
        [GlyphRole.Privacy] = Geometry.Parse("M12 2L21 6V11Q21 18 12 22Q3 18 3 11V6Z M8 12L11 15L16 9"),
        [GlyphRole.Pin] = Geometry.Parse("M6 3H18 M8 3V10L5 14V16H19V14L16 10V3 M12 16V22"),
        [GlyphRole.Filters] = Geometry.Parse("M2 5H22 M5 12H19 M9 19H15"),
        [GlyphRole.Text] = Geometry.Parse("M3 8V4H21V8 M12 4V20 M8 20H16"),
    };

    public static readonly StyledProperty<GlyphRole> RoleProperty =
        AvaloniaProperty.Register<ThemeGlyph, GlyphRole>(nameof(Role));

    public GlyphRole Role
    {
        get => GetValue(RoleProperty);
        set => SetValue(RoleProperty, value);
    }
    internal ThemeKind Palette => ThemeScene.Resolve(ActualThemeVariant);

    /// <summary>Track selection and hover changes to inherited brushes within the current palette.</summary>
    static ThemeGlyph() => AffectsRender<ThemeGlyph>(RoleProperty, ForegroundProperty, EngagementProperty, ConfirmationProperty);

    /// <summary>Request an updated glyph on a palette switch, including system light and dark changes.</summary>
    public ThemeGlyph()
    {
        IsHitTestVisible = false;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    /// <summary>Shares the active theme's emblem with the queue receipt drawn above the card strip.</summary>
    internal static Geometry? QueueEmblem(ThemeKind palette) => palette switch
    {
        ThemeKind.Light => Sun,
        ThemeKind.Dark => Crystal,
        ThemeKind.NewYear => Snow,
        ThemeKind.Dusk => Star,
        _ => ThemeCollectionArt.EmblemGlyph(GlyphRole.Emblem, palette)
    };

    /// <summary>Choose a distinct silhouette for the most frequent actions. Keep common navigation unambiguous.</summary>
    private Geometry Shape(int index) => Role switch
    {
        GlyphRole.Light => Sun,
        GlyphRole.Dark => Crystal,
        GlyphRole.Winter => Snow,
        GlyphRole.Dusk => Star,
        GlyphRole.Save => SaveShapes[index],
        GlyphRole.Copy => CopyShapes[index],
        GlyphRole.Search => SearchShapes[index],
        GlyphRole.Emblem => index switch { 1 => Sun, 2 => Snow, 3 => Star, _ => Crystal },
        _ => Commands[Role]
    };

    /// <summary>Scale the outline and stroke together. Small commands use heavier strokes for readability.</summary>
    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0)
        {
            return;
        }
        var palette = Palette;
        var index = palette switch { ThemeKind.Light => 1, ThemeKind.NewYear => 2, ThemeKind.Dusk => 3, _ => 0 };
        var angular = index == 0 && (!ThemeCollectionArt.HasArtwork(palette) || palette == ThemeKind.Graphite);
        var thickness = size <= 13 ? 2.45 : angular ? 2.15 : 1.95;
        var pen = new Pen(Foreground, thickness, lineCap: angular ? PenLineCap.Square : PenLineCap.Round,
            lineJoin: angular ? PenLineJoin.Bevel : PenLineJoin.Round);
        using var scale = context.PushTransform(Matrix.CreateScale(size / 24, size / 24));
        if (Role is GlyphRole.Options or GlyphRole.Record)
        {
            var count = Role == GlyphRole.Options ? 3 : 1;
            var radius = count == 3 ? 2.4 : 9;
            for (var i = 0; i < count; i++)
            {
                var center = new Point(count == 3 ? 4 + 8 * i : 12, 12);
                context.DrawEllipse(Foreground, null, center, radius, radius);
            }
            return;
        }
        if (DrawCardGlyph(context, pen))
        {
            return;
        }
        if (ThemeCollectionArt.CommandGlyph(palette, Role) is { } command)
        {
            context.DrawGeometry(null, pen, command.Body);
            if (size >= 15)
            {
                var signaturePen = new Pen(Foreground, 1.4, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                context.DrawGeometry(null, signaturePen, command.Signature);
            }
            return;
        }

        context.DrawGeometry(null, pen, ThemeCollectionArt.EmblemGlyph(Role, palette) ?? Shape(index));
    }
}
