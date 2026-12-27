using LogDetective.Application.Definitions;
using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Ldql.Semantics;
using LogDetective.Application.Ldql.Syntax;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Sources;

namespace LogDetective.Application.Ldql.Editing;

public enum CompletionKind
{
    Clause = 0,
    Keyword,
    Field,
    Function,
    Operator,
    Source,
    Value,
}

/// <param name="Insert">Text that replaces <see cref="CompletionResult.Replace"/>.</param>
public sealed record CompletionItem(string Label, string Insert, CompletionKind Kind, string Description);

public sealed record CompletionResult(IReadOnlyList<CompletionItem> Items, TextSpan Replace)
{
    public static readonly CompletionResult Empty = new([], default);
}

/// <summary>What the editor knows besides the query text.</summary>
/// <param name="SampledFields">Names seen in records that were already loaded.</param>
public sealed record CompletionContext(IReadOnlyList<LogSource> Sources, IReadOnlyList<string> SampledFields);

/// <summary>
/// Suggests what can follow at a position. Clauses, operators, functions and fields come from the same registries the
/// engine uses, so an extension of the language shows up here without further work.
/// </summary>
public sealed class CompletionProvider(LdqlEngine engine, IWorkspaceDefinitions definitions)
{
    public CompletionResult Complete(string text, int caret, CompletionContext context)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        var before = text[..caret];
        var tokens = Lexer.Tokenize(before, new DiagnosticBag(before), includeComments: true).SkipLast(1).ToList();
        var last = tokens.LastOrDefault();
        if (last is { Kind: TokenKind.Comment } && (last.Span.End == caret && !last.Text.EndsWith("*/", StringComparison.Ordinal)))
        {
            return CompletionResult.Empty;
        }

        tokens.RemoveAll(t => t.Kind == TokenKind.Comment);
        last = tokens.LastOrDefault();

        // The word being typed is replaced; an open string is replaced only when there are values to offer.
        var typed = string.Empty;
        var replace = new TextSpan(caret, 0);
        var inText = false;
        if (last is not null && last.Span.End == caret && last.Kind is TokenKind.Word or TokenKind.QuotedName)
        {
            typed = last!.Text;
            replace = last.Span;
            tokens.RemoveAt(tokens.Count - 1);
        }
        else if (last is { Kind: TokenKind.Text } && last.Span.End == caret && IsOpen(before, last))
        {
            typed = last.Text;
            replace = last.Span;
            inText = true;
            tokens.RemoveAt(tokens.Count - 1);
        }
        else if (last is { Kind: TokenKind.Number or TokenKind.Duration or TokenKind.Text } && last.Span.End == caret)
        {
            return CompletionResult.Empty;
        }

        var items = Suggest(before, tokens, context)
            .Where(i => (!inText || i.Kind is CompletionKind.Value or CompletionKind.Source) && Matches(i, typed))
            .DistinctBy(i => (i.Label, i.Kind))
            .OrderBy(i => i.Label.StartsWith(typed, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .Take(200)
            .ToList();
        return items.Count == 0 ? CompletionResult.Empty : new CompletionResult(items, replace);
    }

    private IEnumerable<CompletionItem> Suggest(string text, List<Token> tokens, CompletionContext context)
    {
        if (tokens.Count == 0)
        {
            return [new("FROM", "FROM ", CompletionKind.Clause, "Sources to read"), .. Clauses()];
        }

        var previous = tokens[^1];
        if (previous.IsSymbol("."))
        {
            return [];
        }

        var start = ClauseStart(tokens);
        var clause = tokens[start].Text.ToUpperInvariant();
        switch (clause)
        {
            case "FROM":
                return start == tokens.Count - 1 || previous.IsSymbol(",")
                    ? [new("all_sources", "all_sources", CompletionKind.Keyword, "Every enabled source"),
                        .. context.Sources.Select(s => new CompletionItem(s.Name, Printer.Quote(s.Name), CompletionKind.Source, s.ProviderId))]
                    : Clauses();
            case "LAST":
                return previous.IsWord("LAST")
                    ? new[] { "15m", "1h", "24h", "7d" }.Select(d => new CompletionItem(d, d, CompletionKind.Value, "Duration"))
                    : Clauses();
            case "LIMIT":
                return previous.IsWord("LIMIT") ? [] : Clauses();
            case "SINCE":
                return previous.IsWord("SINCE") || previous.IsWord("UNTIL") ? [] : [Keyword("UNTIL", "End of the time range"), .. Clauses()];
            case "GROUP" or "ORDER" or "CORRELATE" or "SEQUENCE" when previous == tokens[start]:
                return [Keyword("BY", string.Empty)];
            case "EXTRACT":
                return Extract(tokens, start, text, context);
            case "SEQUENCE" when Sequence(tokens, start) is { } items:
                return items;
            case "LET" when previous.IsWord("LET") || (previous.IsSymbol(",") && Depth(tokens, start) == 0):
                return [];
        }

        if (previous.IsWord("AS"))
        {
            return [];
        }

        if (!ExpectsOperand(previous))
        {
            return AfterOperand(clause, tokens, start);
        }

        return [.. Values(tokens, context), .. Operands(clause, tokens, start, text, context)];
    }

    private IEnumerable<CompletionItem> Extract(List<Token> tokens, int start, string text, CompletionContext context)
    {
        return (tokens.Count - start) switch
        {
            1 => [],
            2 => [Keyword("FROM", "Field to read")],
            _ when tokens[^1].IsWord("FROM") => Fields(text, tokens[start].Span.Start, context),
            _ when tokens[^1].IsWord("USING") => [Keyword("REGEX", "First group, or the group named 'value'"), Keyword("JSONPATH", "Path such as $.order.id")],
            _ when tokens[^1].Kind == TokenKind.Text => Clauses(),
            _ when tokens[^1].IsWord("REGEX") || tokens[^1].IsWord("JSONPATH") => [],
            _ => [Keyword("USING", "How to take the value")],
        };
    }

    /// <summary>Suggestions specific to SEQUENCE, or null inside a condition and in the list of fields.</summary>
    private static IEnumerable<CompletionItem>? Sequence(List<Token> tokens, int start)
    {
        var previous = tokens[^1];
        if (previous.IsWord("FIND"))
        {
            return Enum.GetValues<SequenceFind>().Select(f => Keyword(Printer.Keyword(f), "Outcome"));
        }

        if (tokens.Skip(start).Any(t => t.IsWord("FIND")))
        {
            return Clauses();
        }

        if (previous.IsWord("BY") || previous.IsWord("AS") || previous.IsWord("REPEAT") || previous.IsWord("TOLERANCE"))
        {
            return previous.IsWord("BY") ? null : [];
        }

        if (previous.IsWord("WITHIN"))
        {
            return new[] { "10s", "30s", "5m", "1h" }.Select(d => new CompletionItem(d, d, CompletionKind.Value, "Duration"));
        }

        IEnumerable<CompletionItem> steps =
        [
            new("\"text\"", "\"\"", CompletionKind.Value, "Event whose message contains a text"),
            new("(condition)", "(", CompletionKind.Value, "Event that satisfies a condition"),
            Keyword("OPTIONAL", "The event may be missing"), Keyword("NOT", "The event must not happen"),
            new("ALL OF", "ALL OF (", CompletionKind.Keyword, "Parallel branches"), new("ANY OF", "ANY OF (", CompletionKind.Keyword, "Alternative branches"),
        ];
        if (previous.IsWord("THEN") || previous.IsWord("OPTIONAL"))
        {
            return steps;
        }

        if (Depth(tokens, start) > 0)
        {
            return null;
        }

        var hasSteps = tokens.Skip(start).Any(t => t.Kind == TokenKind.Text || t.IsSymbol("("));
        return hasSteps
            ? [Keyword("THEN", "Next event"), Keyword("AS", "Name of the event"), Keyword("REPEAT", "Expected count"), Keyword("WITHIN", "Longest wait for this event"), Keyword("FIND", "Outcome to return")]
            : [Keyword("WITHIN", "Longest duration of the sequence"), Keyword("TOLERANCE", "Allowed clock difference"), Keyword("OVERLAPPING", "Sequences may overlap"),
                Keyword("STRICT", "Report other events as unexpected"), .. steps];
    }

    private static IEnumerable<CompletionItem> AfterOperand(string clause, List<Token> tokens, int start)
    {
        if (clause is "WHERE" or "LET" or "SEQUENCE" || Depth(tokens, start) > 0)
        {
            foreach (var op in OperatorTable.All.DistinctBy(o => o.Name))
            {
                yield return new CompletionItem(op.Name, op.Name + " ", CompletionKind.Operator, op.Description);
            }

            yield return Keyword("AND", "Both conditions");
            yield return Keyword("OR", "One of the conditions");
            yield return new CompletionItem("IN", "IN (", CompletionKind.Operator, "One of several values");
            yield return Keyword("NOT IN", "None of several values");
            yield return Keyword("BETWEEN", "In a range, ends included");
            yield return Keyword("IS NULL", "The value is missing");
            yield return Keyword("IS NOT NULL", "There is a value");
        }

        if (Depth(tokens, start) > 0)
        {
            yield break;
        }

        switch (clause)
        {
            case "ORDER":
                yield return Keyword("DESC", "Largest first");
                yield return Keyword("ASC", "Smallest first");
                break;
            case "GROUP":
                yield return Keyword("AGGREGATE", "Values to calculate for each group");
                yield return Keyword("AS", "Name of the column");
                break;
            case "SELECT":
                yield return Keyword("AS", "Name of the column");
                break;
            case "CORRELATE":
                yield return Keyword("WITHIN", "Longest gap inside a group");
                break;
        }

        foreach (var item in Clauses())
        {
            yield return item;
        }
    }

    private IEnumerable<CompletionItem> Operands(string clause, List<Token> tokens, int start, string text, CompletionContext context)
    {
        var fields = Fields(text, tokens[start].Span.Start, context);
        if (clause is "CORRELATE" or "SEQUENCE" && Depth(tokens, start) == 0)
        {
            return fields;
        }

        var inAggregates = clause == "GROUP" && tokens.Skip(start).Any(t => t.IsWord("AGGREGATE")) && Depth(tokens, start) == 0;
        if (inAggregates)
        {
            return AggregateRegistry.All.Values.Select(a => new CompletionItem(a.Name, a.Name + "(", CompletionKind.Function, $"{a.Signature} — {a.Description}"));
        }

        return
        [
            .. fields,
            .. FunctionRegistry.All.Values.Select(f => new CompletionItem(f.Name, f.Name + "(", CompletionKind.Function, $"{f.Signature} — {f.Description}")),
            .. clause is "WHERE" or "SEQUENCE" ? new[] { Keyword("NOT", "Opposite of a condition") } : [],
        ];
    }

    /// <summary>Known values after <c>level =</c> and <c>source =</c>.</summary>
    private static IEnumerable<CompletionItem> Values(List<Token> tokens, CompletionContext context)
    {
        if (tokens.Count < 2 || !OperatorTable.All.Any(o => o.Level == OperatorLevel.Comparison && tokens[^1].IsSymbol(o.Name)))
        {
            return [];
        }

        return FieldResolver.Find(tokens[^2].Text)?.Name switch
        {
            "level" => Enum.GetValues<LogSeverity>().Where(s => s != LogSeverity.Unknown)
                .Select(s => new CompletionItem(s.ToString(), Printer.Quote(s.ToString()), CompletionKind.Value, "Level")),
            "source" => context.Sources.Select(s => new CompletionItem(s.Name, Printer.Quote(s.Name), CompletionKind.Value, "Source")),
            _ => [],
        };
    }

    private IEnumerable<CompletionItem> Fields(string text, int clauseStart, CompletionContext context)
    {
        // The clauses before this one decide which names exist here.
        var prefix = text[..clauseStart];
        var query = Parser.Parse(prefix).Query;
        if (query.Clauses.Any(c => c is SelectClause or GroupClause or CorrelateClause or SequenceClause))
        {
            return engine.Analyze(prefix, context.Sources).Plan?.Columns.Select(c => Field(c.Name, $"Column, {c.Type}")) ?? [];
        }

        var calculated = query.Clauses.SelectMany(c => c switch
        {
            ExtractClause e => [e.Name],
            LetClause l => l.Items.Select(i => i.Name!),
            _ => Enumerable.Empty<string>(),
        });
        var known = FieldResolver.KnownFields.Select(f => f.Name).ToHashSet(FieldNameComparer.Instance);
        return
        [
            .. calculated.Select(n => Field(n, "Calculated in this query")),
            .. definitions.VirtualFields.Where(v => v.IsEnabled).Select(v => Field(v.Name, $"Virtual field: {v.Expression}")),
            .. FieldResolver.KnownFields.Select(f => Field(f.Name, $"{f.Description} ({f.Type})")),
            .. context.SampledFields.Where(n => !known.Contains(n)).Select(n => Field(n, "Field of the loaded records")),
        ];

        static CompletionItem Field(string name, string description) => new(name, Printer.Name(name), CompletionKind.Field, description);
    }

    private static IEnumerable<CompletionItem> Clauses() => ClauseTable.All.Select(c =>
        new CompletionItem(string.Join(' ', c.Keywords), string.Join(' ', c.Keywords) + " ", CompletionKind.Clause, c.Description));

    private static CompletionItem Keyword(string word, string description) => new(word, word + " ", CompletionKind.Keyword, description);

    private static int ClauseStart(List<Token> tokens)
    {
        for (var i = tokens.Count - 1; i > 0; i--)
        {
            var isName = tokens[i - 1].IsSymbol(".") || (tokens[i - 1].IsWord("BY") && !tokens[i].IsWord("LIMIT"));
            if (!isName && ClauseTable.All.Any(c => tokens[i].IsWord(c.Keywords[0])))
            {
                return i;
            }
        }

        return 0;
    }

    private static int Depth(List<Token> tokens, int start)
    {
        var depth = 0;
        foreach (var token in tokens.Skip(start))
        {
            depth += token.IsSymbol("(") ? 1 : token.IsSymbol(")") ? -1 : 0;
        }

        return depth;
    }

    private static bool ExpectsOperand(Token previous) => previous.Kind switch
    {
        TokenKind.Symbol => previous.Text is not (")" or "]"),
        TokenKind.Word => Classifier.IsKeyword(previous.Text) && !(previous.IsWord("NULL") || previous.IsWord("TRUE") || previous.IsWord("FALSE") || previous.IsWord("DESC") || previous.IsWord("ASC")),
        _ => false,
    };

    private static bool IsOpen(string text, Token token) => token.Span.Length < 2 || text[token.Span.End - 1] != text[token.Span.Start];

    private static bool Matches(CompletionItem item, string typed) =>
        typed.Length == 0 || item.Label.Contains(typed, StringComparison.OrdinalIgnoreCase) || FieldNames.Normalize(item.Label).Contains(FieldNames.Normalize(typed), StringComparison.Ordinal);
}
