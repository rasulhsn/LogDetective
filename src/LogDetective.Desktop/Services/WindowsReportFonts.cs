using System.Windows;
using System.Windows.Media;
using LogDetective.Application.Reporting;

namespace LogDetective.Desktop.Services;

/// <summary>Fonts of Windows for PDF reports: Segoe UI, then fonts for symbols and East Asian text.</summary>
public sealed class WindowsReportFonts : IReportFonts
{
    private static readonly string[] Families = ["Segoe UI", "Arial", "Segoe UI Symbol", "Microsoft YaHei", "Yu Gothic", "Malgun Gothic", "Nirmala UI"];

    private readonly Lazy<IReadOnlyList<IReportFont>> _regular = new(() => Load(FontWeights.Normal));
    private readonly Lazy<IReadOnlyList<IReportFont>> _bold = new(() => Load(FontWeights.Bold));

    public IReadOnlyList<IReportFont> Regular => _regular.Value;

    public IReadOnlyList<IReportFont> Bold => _bold.Value;

    private static List<IReportFont> Load(FontWeight weight)
    {
        var fonts = new List<IReportFont>();
        foreach (var family in Families)
        {
            // A family that is not installed resolves to a substitute, which must not be used under the wrong name.
            if (new Typeface(new FontFamily(family), FontStyles.Normal, weight, FontStretches.Normal).TryGetGlyphTypeface(out var glyphs) &&
                glyphs.Win32FamilyNames.Values.Any(n => n.StartsWith(family, StringComparison.OrdinalIgnoreCase)) &&
                glyphs.EmbeddingRights is not (FontEmbeddingRight.RestrictedLicense or FontEmbeddingRight.EditableButNoSubsetting or FontEmbeddingRight.InstallableButNoSubsetting
                    or FontEmbeddingRight.PreviewAndPrintButNoSubsetting))
            {
                fonts.Add(new Font(family, glyphs));
            }
        }

        return fonts.Count > 0 ? fonts : throw new InvalidOperationException("Windows has no font that may be embedded in a PDF. Save the report as HTML instead.");
    }

    private sealed class Font(string name, GlyphTypeface face) : IReportFont
    {
        public string Name => name;

        public double Ascent => face.Baseline;

        public double Descent => face.Height - face.Baseline;

        public ushort? GlyphOf(int codePoint) => face.CharacterToGlyphMap.TryGetValue(codePoint, out var glyph) ? glyph : null;

        public double WidthOf(ushort glyph) => face.AdvanceWidths[glyph];

        public byte[] Subset(IReadOnlyCollection<ushort> glyphs) => face.ComputeSubset(glyphs.Prepend((ushort)0).ToHashSet());
    }
}
