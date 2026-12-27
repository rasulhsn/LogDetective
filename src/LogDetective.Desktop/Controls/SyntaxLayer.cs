using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LogDetective.Application.Ldql.Editing;
using LogDetective.Application.Ldql.Syntax;

namespace LogDetective.Desktop.Controls;

/// <summary>
/// Draws the coloured text and the error underlines of an editor. The text box below keeps its text transparent and does
/// everything else: caret, selection, undo and input methods.
/// </summary>
internal sealed class SyntaxLayer : FrameworkElement
{
    private readonly TextBox _editor;
    private string? _classifiedText;
    private IReadOnlyList<ClassifiedSpan> _spans = [];

    public SyntaxLayer(TextBox editor)
    {
        _editor = editor;
        IsHitTestVisible = false;
        ClipToBounds = true;
        editor.TextChanged += (_, _) => InvalidateVisual();
        editor.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => InvalidateVisual()));
        editor.SizeChanged += (_, _) => InvalidateVisual();
    }

    public IReadOnlyList<LdqlDiagnostic> Diagnostics { get; set; } = [];

    protected override void OnRender(DrawingContext context)
    {
        var text = _editor.Text;
        var first = _editor.GetFirstVisibleLineIndex();
        var last = _editor.GetLastVisibleLineIndex();
        if (text.Length == 0 || first < 0 || last < first)
        {
            return;
        }

        if (!ReferenceEquals(text, _classifiedText))
        {
            _classifiedText = text;
            _spans = Classifier.Classify(text);
        }

        var from = _editor.GetCharacterIndexFromLineIndex(first);
        var to = last + 1 < _editor.LineCount ? _editor.GetCharacterIndexFromLineIndex(last + 1) : text.Length;
        var typeface = new Typeface(_editor.FontFamily, _editor.FontStyle, _editor.FontWeight, _editor.FontStretch);
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Characters the lexer rejects have no span; they are drawn like names so nothing becomes invisible.
        var position = from;
        foreach (var span in _spans)
        {
            if (span.Span.End <= from)
            {
                continue;
            }

            if (span.Span.Start >= to)
            {
                break;
            }

            Draw(position, Math.Max(position, span.Span.Start), "ForegroundBrush");
            Draw(Math.Max(position, span.Span.Start), Math.Min(span.Span.End, to), BrushKey(span.Class));
            position = Math.Min(span.Span.End, to);
        }

        Draw(position, to, "ForegroundBrush");
        foreach (var diagnostic in Diagnostics)
        {
            Underline(context, diagnostic, text, from, to);
        }

        void Draw(int start, int end, string brush)
        {
            while (start < end)
            {
                var newline = text.IndexOf('\n', start, end - start);
                var stop = newline < 0 ? end : newline;
                var piece = text[start..stop].TrimEnd('\r');
                if (!string.IsNullOrWhiteSpace(piece))
                {
                    var origin = _editor.GetRectFromCharacterIndex(start);
                    if (!origin.IsEmpty)
                    {
                        context.DrawText(new FormattedText(piece, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, _editor.FontSize,
                            (Brush)FindResource(brush), pixelsPerDip), origin.TopLeft);
                    }
                }

                start = stop + 1;
            }
        }
    }

    private void Underline(DrawingContext context, LdqlDiagnostic diagnostic, string text, int from, int to)
    {
        var start = Math.Clamp(diagnostic.Span.Start, 0, text.Length);
        var end = Math.Clamp(Math.Max(diagnostic.Span.End, start + 1), start, text.Length);
        if (end < from || start > to)
        {
            return;
        }

        var newline = text.IndexOf('\n', start, end - start);
        var left = _editor.GetRectFromCharacterIndex(start);
        var right = _editor.GetRectFromCharacterIndex(newline < 0 ? end : newline);
        if (left.IsEmpty || right.IsEmpty)
        {
            return;
        }

        var width = Math.Max(8, right.Left - left.Left);
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(left.Left, left.Bottom), false, false);
            for (var x = 2.0; x <= width; x += 2)
            {
                g.LineTo(new Point(left.Left + x, left.Bottom - (x % 4 == 0 ? 0 : 2)), true, false);
            }
        }

        geometry.Freeze();
        var brush = (Brush)FindResource(diagnostic.Severity == LdqlSeverity.Error ? "SeverityErrorBrush" : "SeverityWarningBrush");
        context.DrawGeometry(null, new Pen(brush, 1), geometry);
    }

    private static string BrushKey(TokenClass c) => c switch
    {
        TokenClass.Keyword => "SyntaxKeywordBrush",
        TokenClass.Function => "SyntaxFunctionBrush",
        TokenClass.Text => "SyntaxTextBrush",
        TokenClass.Number => "SyntaxNumberBrush",
        TokenClass.Comment => "MutedForegroundBrush",
        _ => "ForegroundBrush",
    };
}

/// <summary>Line numbers next to an editor.</summary>
internal sealed class LineNumberLayer : FrameworkElement
{
    private readonly TextBox _editor;

    public LineNumberLayer(TextBox editor)
    {
        _editor = editor;
        Width = 34;
        ClipToBounds = true;
        editor.TextChanged += (_, _) => InvalidateVisual();
        editor.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => InvalidateVisual()));
        editor.SizeChanged += (_, _) => InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        // Before the first layout the text box has no lines.
        if (_editor.LineCount <= 0)
        {
            return;
        }

        var typeface = new Typeface(_editor.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var brush = (Brush)FindResource("MutedForegroundBrush");
        var first = Math.Max(0, _editor.GetFirstVisibleLineIndex());
        for (var line = first; line <= Math.Max(first, _editor.GetLastVisibleLineIndex()); line++)
        {
            var index = _editor.GetCharacterIndexFromLineIndex(Math.Min(line, Math.Max(0, _editor.LineCount - 1)));
            var rect = index < 0 ? Rect.Empty : _editor.GetRectFromCharacterIndex(index);
            if (rect.IsEmpty)
            {
                continue;
            }

            var text = new FormattedText((line + 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                typeface, _editor.FontSize, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            context.DrawText(text, new Point(ActualWidth - text.Width - 6, rect.Top));
        }
    }
}
