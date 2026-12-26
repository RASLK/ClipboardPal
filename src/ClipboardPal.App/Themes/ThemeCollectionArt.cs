using Avalonia.Media;
using ClipboardPal.Core.Models;

namespace ClipboardPal;

/// <summary>Shares the appearance collection's motifs across scenes, swatches, toolbar icons, and save feedback.</summary>
internal static class ThemeCollectionArt
{
    /// <summary>Paths use a 24-unit view box, including the small signature above a toolbar command.</summary>
    private sealed record Motif(string Emblem, string Signature, string Success, uint Accent);

    private static readonly Dictionary<ThemeKind, Motif> Motifs = new()
    {
        [ThemeKind.Graphite] = new(
            "M3 9L12 3 21 9 12 15Z M3 13L12 19 21 13 M3 17L12 22 21 17",
            "M17 3L20 1.5 23 3 20 4.5Z M17 5.5L20 7 23 5.5",
            "M2 8L12 3 22 8 12 13Z M2 13L7 15.5 M2 17L12 22 22 17 M9 16L12 19 20 12", 0xFFD4DEE9),
        [ThemeKind.Nordic] = new(
            "M2 17L8 7 12 13 16 4 22 17 M5 13L8 12 10 14 M14 9L16 8 18 10 M3 21H9 M12 21H21",
            "M17 6.5L19 3 20.5 5.5 22 2 23.5 6.5",
            "M2 15L8 5 12 12 17 3 22 15 M7 18L11 21 17 16 M2 21H4 M20 21H22", 0xFF245E7E),
        [ThemeKind.Aurora] = new(
            "M2 16C7 16 6 6 11 6S15 15 22 5 M2 20C8 20 8 10 12 10S16 17 22 10",
            "M17 6C20 6 19 2 21 2S22 3.5 23.5 2",
            "M2 13C6 13 6 5 10 5S15 10 22 3 M2 17C6 17 8 11 11 11S16 14 22 7 M8 18L11 21 19 15", 0xFF88E6BC),
        [ThemeKind.Forest] = new(
            "M5 22Q14 15 17 3 M11 16Q4 16 4 9Q9 9 12 13 M13 13Q20 14 21 8Q16 8 14 10 M16 8Q12 6 14 2",
            "M17.5 7.5L22 2 M19.5 5.5Q17 5.5 17 3 M21 4.5Q23.5 4 23.5 2",
            "M3 14Q6 3 21 4Q21 17 11 19 M3 21L11 13 M9 17L13 20 22 11", 0xFFBDD992),
        [ThemeKind.Paper] = new(
            "M5 3H15L20 8V21H5Z M15 3V8H20 M8 12H17 M8 15H17 M8 18H14",
            "M17.5 1.5H21L23 3.5V7H17.5Z M21 1.5V3.5H23",
            "M5 2H15L20 7V14 M15 2V7H20 M5 2V22H19 M8 11H15 M8 14H12 M10 17L13 20 22 11", 0xFF704D31),
        [ThemeKind.Midnight] = new(
            "M12 5A7 7 0 1 1 12 19A7 7 0 1 1 12 5 M2 17Q5 9 20 7Q24 7 22 11Q16 18 3 19 M19 2V5 M17.5 3.5H20.5",
            "M17 6Q20 2 23 3Q23 6 18 7 M21 1V2.5",
            "M12 4A8 8 0 1 1 12 20A8 8 0 1 1 12 4 M7 12L11 16 17 9 M1 16Q5 9 18 6 M20 6Q25 6 21 11", 0xFFBCC7FF),
        [ThemeKind.Autumn] = new(
            "M3 21L10 15 M7 17Q3 10 10 5L12 8 16 3 18 8 22 7Q21 16 11 18Z M11 17L16 9",
            "M17 7L20 4 M18 6Q17 2 23 1.5Q23 6 18 6",
            "M3 21L7 17 M6 16Q3 9 10 5L12 8 16 3 18 8 22 7Q22 11 19 14 M9 15L13 19 23 10", 0xFFFFBD86)
    };

    /// <summary>Geometry is first needed by Avalonia controls, independently of Skia-only scene rendering.</summary>
    private static class Shapes
    {
        internal static readonly Dictionary<ThemeKind, (Geometry Emblem, Geometry Signature, Geometry Success)> ByTheme =
            Motifs.ToDictionary(entry => entry.Key, entry =>
                (Geometry.Parse(entry.Value.Emblem), Geometry.Parse(entry.Value.Signature), Geometry.Parse(entry.Value.Success)));

        internal static readonly Geometry Save =
            Geometry.Parse("M10 3V15 M5 10L10 15 15 10 M2.5 15V20Q2.5 22 5 22H19Q21.5 22 21.5 20V15");
        internal static readonly Geometry Copy =
            Geometry.Parse("M13 2H6Q3 2 3 5V15 M9 8H17L21 12V21H9Z M17 8V12H21");
        internal static readonly Geometry Search =
            Geometry.Parse("M9 2A7 7 0 1 0 9 16A7 7 0 1 0 9 2 M14 14L21 21");
    }

    /// <summary>Reports whether the appearance uses the expanded collection's custom geometry.</summary>
    internal static bool HasArtwork(ThemeKind theme) => Motifs.ContainsKey(theme);

    /// <summary>Supplies the compact animated emblem to the Skia scene renderer.</summary>
    internal static (string Path, uint Accent) SceneEmblem(ThemeKind theme)
    {
        var motif = Motifs[theme];
        return (motif.Emblem, motif.Accent);
    }

    /// <summary>Chooses a swatch's named symbol or the active palette's emblem.</summary>
    internal static Geometry? EmblemGlyph(GlyphRole role, ThemeKind active)
    {
        var theme = role switch
        {
            GlyphRole.Emblem => active,
            GlyphRole.Graphite => ThemeKind.Graphite,
            GlyphRole.Nordic => ThemeKind.Nordic,
            GlyphRole.Aurora => ThemeKind.Aurora,
            GlyphRole.Forest => ThemeKind.Forest,
            GlyphRole.Paper => ThemeKind.Paper,
            GlyphRole.Midnight => ThemeKind.Midnight,
            GlyphRole.Autumn => ThemeKind.Autumn,
            _ => ThemeKind.System
        };
        return HasArtwork(theme) ? Shapes.ByTheme[theme].Emblem : null;
    }

    /// <summary>Returns the active theme's confirmation outline for the existing feedback animation.</summary>
    internal static Geometry? SuccessGlyph(ThemeKind theme) =>
        HasArtwork(theme) ? Shapes.ByTheme[theme].Success : null;

    /// <summary>Exposes the same confirmation stroke in 24 design units to the native Skia tray renderer.</summary>
    internal static string? SuccessPath(ThemeKind theme) =>
        Motifs.TryGetValue(theme, out var motif) ? motif.Success : null;

    /// <summary>Preserves the command silhouette and adds the palette's signature in its free corner.</summary>
    internal static (Geometry Body, Geometry Signature)? CommandGlyph(ThemeKind theme, GlyphRole role)
    {
        if (!HasArtwork(theme))
        {
            return null;
        }

        var body = role switch
        {
            GlyphRole.Save => Shapes.Save,
            GlyphRole.Copy => Shapes.Copy,
            GlyphRole.Search => Shapes.Search,
            _ => null
        };
        return body is null ? null : (body, Shapes.ByTheme[theme].Signature);
    }
}
