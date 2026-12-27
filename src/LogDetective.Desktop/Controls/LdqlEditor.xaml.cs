using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LogDetective.Application.Ldql.Editing;
using LogDetective.Application.Ldql.Syntax;

namespace LogDetective.Desktop.Controls;

/// <summary>Query editor with syntax colours, error underlines and completion. It knows the language only through its properties.</summary>
public partial class LdqlEditor : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(LdqlEditor), new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty DiagnosticsProperty = DependencyProperty.Register(
        nameof(Diagnostics), typeof(IReadOnlyList<LdqlDiagnostic>), typeof(LdqlEditor), new PropertyMetadata(null, OnDiagnosticsChanged));

    /// <summary>Returns suggestions for a text and a caret position.</summary>
    public static readonly DependencyProperty CompletionSourceProperty = DependencyProperty.Register(
        nameof(CompletionSource), typeof(Func<string, int, CompletionResult>), typeof(LdqlEditor));

    private readonly SyntaxLayer _syntax;
    private readonly LineNumberLayer _lines;
    private CompletionResult _result = CompletionResult.Empty;
    private bool _inserting;

    public LdqlEditor()
    {
        InitializeComponent();
        _syntax = new SyntaxLayer(Input);
        _lines = new LineNumberLayer(Input);
        Surface.Children.Insert(1, _syntax);
        Gutter.Content = _lines;
        Input.PreviewKeyDown += OnPreviewKeyDown;
        Input.TextChanged += OnTextChanged;
        Input.MouseMove += OnMouseMove;
        Input.LostKeyboardFocus += (_, _) => Completion.IsOpen = false;
        Items.PreviewMouseLeftButtonUp += (_, _) => Accept();
        // The layers read theme brushes while drawing, so a theme change needs a redraw.
        IsVisibleChanged += (_, _) => Redraw();
        Loaded += (_, _) => Redraw();
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public IReadOnlyList<LdqlDiagnostic>? Diagnostics
    {
        get => (IReadOnlyList<LdqlDiagnostic>?)GetValue(DiagnosticsProperty);
        set => SetValue(DiagnosticsProperty, value);
    }

    public Func<string, int, CompletionResult>? CompletionSource
    {
        get => (Func<string, int, CompletionResult>?)GetValue(CompletionSourceProperty);
        set => SetValue(CompletionSourceProperty, value);
    }

    /// <summary>Moves the caret to a problem and selects it.</summary>
    public void Select(TextSpan span)
    {
        Input.Focus();
        var start = Math.Clamp(span.Start, 0, Input.Text.Length);
        Input.Select(start, Math.Clamp(span.Length, 0, Input.Text.Length - start));
        Input.ScrollToLine(Math.Max(0, Input.GetLineIndexFromCharacterIndex(start)));
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        // The Foreground of the control follows the theme through inheritance.
        if (e.Property == ForegroundProperty && _syntax is not null)
        {
            Redraw();
        }
    }

    private static void OnDiagnosticsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var editor = (LdqlEditor)d;
        editor._syntax.Diagnostics = (IReadOnlyList<LdqlDiagnostic>?)e.NewValue ?? [];
        editor._syntax.InvalidateVisual();
    }

    private void Redraw()
    {
        _syntax.InvalidateVisual();
        _lines.InvalidateVisual();
    }

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_inserting || !Input.IsKeyboardFocused)
        {
            return;
        }

        var added = e.Changes.Sum(c => c.AddedLength);
        var previous = Input.CaretIndex > 0 ? Input.Text[Input.CaretIndex - 1] : ' ';
        if (added == 1 && (char.IsLetterOrDigit(previous) || previous is '_' or '"') || Completion.IsOpen)
        {
            ShowCompletion();
        }
    }

    private void ShowCompletion()
    {
        _result = CompletionSource?.Invoke(Input.Text, Input.CaretIndex) ?? CompletionResult.Empty;
        // A complete word needs no suggestion of itself.
        var typed = Input.Text.Substring(_result.Replace.Start, _result.Replace.Length);
        if (_result.Items.Count == 0 || (_result.Items.Count == 1 && _result.Items[0].Label.Equals(typed, StringComparison.OrdinalIgnoreCase)))
        {
            Completion.IsOpen = false;
            return;
        }

        Items.ItemsSource = _result.Items;
        Items.SelectedIndex = 0;
        Items.ScrollIntoView(_result.Items[0]);
        var rect = Input.GetRectFromCharacterIndex(_result.Replace.Start);
        Completion.HorizontalOffset = rect.IsEmpty ? 0 : rect.Left;
        Completion.VerticalOffset = rect.IsEmpty ? 0 : rect.Bottom + 2;
        Completion.IsOpen = true;
    }

    private void Accept()
    {
        if (Items.SelectedItem is not CompletionItem item)
        {
            return;
        }

        Completion.IsOpen = false;
        _inserting = true;
        try
        {
            Input.Select(_result.Replace.Start, _result.Replace.Length);
            Input.SelectedText = item.Insert;
            // Inside a pair of quotes the caret goes between them.
            Input.Select(_result.Replace.Start + item.Insert.Length - (item.Insert == "\"\"" ? 1 : 0), 0);
        }
        finally
        {
            _inserting = false;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ShowCompletion();
            e.Handled = true;
            return;
        }

        if (Completion.IsOpen)
        {
            switch (e.Key)
            {
                case Key.Down or Key.Up:
                    Items.SelectedIndex = Math.Clamp(Items.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, Items.Items.Count - 1);
                    Items.ScrollIntoView(Items.SelectedItem);
                    e.Handled = true;
                    return;
                case Key.Enter or Key.Tab when Keyboard.Modifiers == ModifierKeys.None:
                    Accept();
                    e.Handled = true;
                    return;
                case Key.Escape:
                    Completion.IsOpen = false;
                    e.Handled = true;
                    return;
            }
        }

        if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None && !Input.IsReadOnly)
        {
            Input.SelectedText = "  ";
            Input.Select(Input.SelectionStart + Input.SelectionLength, 0);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && !Input.IsReadOnly)
        {
            // A new line starts at the indentation of the current one.
            var lineStart = Input.CaretIndex == 0 ? 0 : Input.Text.LastIndexOf('\n', Input.CaretIndex - 1) + 1;
            var indent = Input.Text.Skip(lineStart).Take(Input.CaretIndex - lineStart).TakeWhile(c => c == ' ').Count();
            Input.SelectedText = Environment.NewLine + new string(' ', indent);
            Input.Select(Input.SelectionStart + Input.SelectionLength, 0);
            e.Handled = true;
        }
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        var index = Diagnostics is { Count: > 0 } ? Input.GetCharacterIndexFromPoint(e.GetPosition(Input), snapToText: false) : -1;
        var hit = index < 0 ? null : Diagnostics!.FirstOrDefault(d => index >= d.Span.Start && index < Math.Max(d.Span.End, d.Span.Start + 1));
        if (!Equals(Input.ToolTip, hit?.Message))
        {
            Input.ToolTip = hit?.Message;
        }
    }
}
