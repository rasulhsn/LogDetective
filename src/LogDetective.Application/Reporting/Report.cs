namespace LogDetective.Application.Reporting;

/// <summary>A finished report, independent of the file format.</summary>
public sealed record Report(string Title, DateTimeOffset CreatedAt, IReadOnlyList<ReportBlock> Blocks);

public abstract record ReportBlock;

public sealed record HeadingBlock(string Text, int Level = 1) : ReportBlock;

public enum TextStyle
{
    Normal = 0,
    Muted,

    /// <summary>Limits the conclusions that the report allows. Always visibly marked.</summary>
    Warning,
    Strong,
}

public sealed record TextBlock(string Text, TextStyle Style = TextStyle.Normal) : ReportBlock;

/// <param name="Weight">Share of the width.</param>
public sealed record ReportColumn(string Name, double Weight = 1);

public sealed record TableBlock(IReadOnlyList<ReportColumn> Columns, IReadOnlyList<IReadOnlyList<string>> Rows) : ReportBlock;

public sealed record FigureBlock(Drawing Drawing, string Caption) : ReportBlock;

/// <summary>A picture made of simple shapes, so that every format can draw it without a graphics library.</summary>
public sealed record Drawing(double Width, double Height, IReadOnlyList<Shape> Shapes);

public abstract record Shape;

public sealed record LineShape(double X1, double Y1, double X2, double Y2, string Color, double Thickness = 1, bool IsDashed = false) : Shape;

public sealed record BoxShape(double X, double Y, double Width, double Height, string? Fill, string? Stroke = null, bool IsDashed = false) : Shape;

public sealed record CircleShape(double X, double Y, double Radius, string? Fill, string? Stroke = null) : Shape;

public sealed record PolygonShape(IReadOnlyList<(double X, double Y)> Points, string Fill) : Shape;

public enum TextAnchor
{
    Start = 0,
    Middle,
    End,
}

/// <param name="Y">Baseline.</param>
public sealed record LabelShape(double X, double Y, string Text, double Size, string Color, bool IsBold = false, TextAnchor Anchor = TextAnchor.Start) : Shape;

/// <summary>Colours of the light theme; reports are read and printed on white.</summary>
internal static class ReportColors
{
    public const string Text = "#1F2328";
    public const string Muted = "#5F6671";
    public const string Line = "#D5D9E0";
    public const string Accent = "#2266D9";
    public const string Error = "#C4302B";
    public const string Warning = "#9A6A00";
    public const string WarningBackground = "#FFF3D6";
    public const string HeaderBackground = "#F1F3F6";

    private static readonly string[] Series = ["#257DE0", "#F47230", "#00B894", "#F2A600", "#EE7FAC", "#008A17", "#6A4CE2"];

    public static string Of(int series) => series >= 0 && series < Series.Length ? Series[series] : "#8A919C";
}
