using System.Globalization;
using System.Text;
using LogDetective.Application.Fields;

namespace LogDetective.Application.Ldql.Syntax;

public enum TokenKind
{
    /// <summary>A name or keyword. Which one it is depends on the position, so keywords can be used as field names.</summary>
    Word = 0,

    /// <summary>A name in backticks; never a keyword.</summary>
    QuotedName,
    Text,
    Number,
    Duration,
    Symbol,
    Comment,
    End,
}

public sealed record Token(TokenKind Kind, string Text, object? Value, TextSpan Span)
{
    public bool IsWord(string keyword) => Kind == TokenKind.Word && Text.Equals(keyword, StringComparison.OrdinalIgnoreCase);

    public bool IsSymbol(string symbol) => Kind == TokenKind.Symbol && Text == symbol;
}

/// <summary>Splits query text into tokens. It never fails: problems become diagnostics and scanning continues.</summary>
public static class Lexer
{
    private static readonly string[] Symbols = ["<=", ">=", "!=", "<>", "==", "(", ")", "[", "]", ",", ".", "=", "<", ">", "+", "-", "*", "/", "%"];

    public static IReadOnlyList<Token> Tokenize(string text, DiagnosticBag diagnostics, bool includeComments = false)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            var start = i;
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (At(text, i, "--"))
            {
                i = text.IndexOf('\n', i) is var end && end < 0 ? text.Length : end;
                AddComment();
                continue;
            }

            if (At(text, i, "/*"))
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    diagnostics.Error(new TextSpan(start, text.Length - start), "The comment is not closed.");
                }

                i = end < 0 ? text.Length : end + 2;
                AddComment();
                continue;
            }

            if (char.IsLetter(c) || c is '_' or '@')
            {
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '@'))
                {
                    i++;
                }

                Add(TokenKind.Word, text[start..i], null);
                continue;
            }

            if (char.IsAsciiDigit(c))
            {
                ReadNumber();
                continue;
            }

            if (c is '"' or '\'')
            {
                ReadText(c);
                continue;
            }

            if (c == '`')
            {
                var end = text.IndexOf('`', i + 1);
                i = end < 0 ? text.Length : end + 1;
                var name = end < 0 ? text[(start + 1)..] : text[(start + 1)..end];
                if (end < 0 || name.Length == 0)
                {
                    diagnostics.Error(new TextSpan(start, i - start), end < 0 ? "The quoted name is not closed." : "The name is empty.");
                }

                Add(TokenKind.QuotedName, name, null);
                continue;
            }

            if (Array.Find(Symbols, s => At(text, i, s)) is { } symbol)
            {
                i += symbol.Length;
                Add(TokenKind.Symbol, symbol, null);
                continue;
            }

            i++;
            diagnostics.Error(new TextSpan(start, 1), $"'{c}' is not expected here.");

            void Add(TokenKind kind, string value, object? parsed) => tokens.Add(new Token(kind, value, parsed, new TextSpan(start, i - start)));

            void AddComment()
            {
                if (includeComments)
                {
                    Add(TokenKind.Comment, text[start..i], null);
                }
            }

            void ReadNumber()
            {
                while (i < text.Length && char.IsAsciiDigit(text[i]))
                {
                    i++;
                }

                var isInteger = true;
                if (i + 1 < text.Length && text[i] == '.' && char.IsAsciiDigit(text[i + 1]))
                {
                    isInteger = false;
                    for (i++; i < text.Length && char.IsAsciiDigit(text[i]);)
                    {
                        i++;
                    }
                }

                var digits = text[start..i];
                var unitStart = i;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                {
                    i++;
                }

                if (i > unitStart)
                {
                    if (DurationText.TryParse(text[start..i], out var duration))
                    {
                        Add(TokenKind.Duration, text[start..i], duration);
                        return;
                    }

                    diagnostics.Error(new TextSpan(unitStart, i - unitStart),
                        $"'{text[unitStart..i]}' is not a duration unit. Use {string.Join(", ", DurationText.Units.Select(u => u.Suffix).Where(s => char.IsAscii(s[0])))}.");
                }

                object value = isInteger && long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var l)
                    ? (object)l
                    : double.Parse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
                Add(TokenKind.Number, digits, value);
            }

            void ReadText(char quote)
            {
                var builder = new StringBuilder();
                for (i++; i < text.Length && text[i] != quote; i++)
                {
                    // Unknown escapes keep the backslash, so regular expressions can be written naturally.
                    if (text[i] == '\\' && i + 1 < text.Length && Unescape(text[i + 1]) is { } escaped)
                    {
                        builder.Append(escaped);
                        i++;
                    }
                    else
                    {
                        builder.Append(text[i]);
                    }
                }

                if (i >= text.Length)
                {
                    diagnostics.Error(new TextSpan(start, text.Length - start), $"The text is not closed. Add {quote}.");
                }
                else
                {
                    i++;
                }

                Add(TokenKind.Text, builder.ToString(), builder.ToString());
            }
        }

        tokens.Add(new Token(TokenKind.End, string.Empty, null, new TextSpan(text.Length, 0)));
        return tokens;
    }

    private static char? Unescape(char c) => c switch
    {
        '\\' => '\\',
        '"' => '"',
        '\'' => '\'',
        'n' => '\n',
        'r' => '\r',
        't' => '\t',
        _ => null,
    };

    private static bool At(string text, int index, string value) => string.CompareOrdinal(text, index, value, 0, value.Length) == 0;
}
