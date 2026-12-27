using LogDetective.Application.Ldql.Semantics;
using LogDetective.Application.Ldql.Syntax;

namespace LogDetective.Application.Ldql.Editing;

public enum TokenClass
{
    Name = 0,
    Keyword,
    Function,
    Text,
    Number,
    Operator,
    Comment,
}

public sealed record ClassifiedSpan(TextSpan Span, TokenClass Class);

/// <summary>Classifies the parts of a query for syntax highlighting. It uses the parser's own lexer and tables.</summary>
public static class Classifier
{
    private static readonly HashSet<string> Keywords = new(
        ClauseTable.All.SelectMany(c => c.Keywords)
            .Concat(OperatorTable.All.SelectMany(o => o.Words).Where(w => char.IsLetter(w[0])))
            .Concat(Enum.GetValues<SequenceFind>().Select(Printer.Keyword))
            .Concat([
                "FROM", "UNTIL", "USING", "REGEX", "JSONPATH", "WITHIN", "AGGREGATE", "AS", "ASC", "DESC", "AND", "OR", "NOT", "IN", "BETWEEN", "IS",
                "NULL", "TRUE", "FALSE", "THEN", "FIND", "OPTIONAL", "REPEAT", "TO", "ALL", "OF", "TOLERANCE", "OVERLAPPING", "STRICT",
            ]),
        StringComparer.OrdinalIgnoreCase);

    public static bool IsKeyword(string word) => Keywords.Contains(word);

    public static IReadOnlyList<ClassifiedSpan> Classify(string text)
    {
        var tokens = Lexer.Tokenize(text, new DiagnosticBag(text), includeComments: true);
        var result = new List<ClassifiedSpan>(tokens.Count);
        for (var i = 0; i < tokens.Count - 1; i++)
        {
            result.Add(new ClassifiedSpan(tokens[i].Span, Classify(tokens, i)));
        }

        return result;
    }

    private static TokenClass Classify(IReadOnlyList<Token> tokens, int index)
    {
        var token = tokens[index];
        return token.Kind switch
        {
            TokenKind.Comment => TokenClass.Comment,
            TokenKind.Text => TokenClass.Text,
            TokenKind.Number or TokenKind.Duration => TokenClass.Number,
            TokenKind.Symbol => TokenClass.Operator,
            TokenKind.QuotedName => TokenClass.Name,
            _ when index > 0 && tokens[index - 1].IsSymbol(".") => TokenClass.Name,
            _ when tokens[index + 1].IsSymbol("(") && (FunctionRegistry.All.ContainsKey(token.Text) || AggregateRegistry.All.ContainsKey(token.Text)) => TokenClass.Function,
            _ => IsKeyword(token.Text) ? TokenClass.Keyword : TokenClass.Name,
        };
    }
}
