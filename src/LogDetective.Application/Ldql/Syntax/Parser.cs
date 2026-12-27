using LogDetective.Application.Fields;

namespace LogDetective.Application.Ldql.Syntax;

public sealed record ParseResult(LdqlQuery Query, IReadOnlyList<LdqlDiagnostic> Diagnostics)
{
    public bool HasErrors => Diagnostics.Any(d => d.Severity == LdqlSeverity.Error);
}

/// <summary>
/// Recursive descent parser for LDQL. After an error it continues with the next clause, so an editor sees every
/// problem at once. Clauses and operators come from <see cref="ClauseTable"/> and <see cref="OperatorTable"/>.
/// </summary>
public sealed class Parser
{
    private const int MaxDepth = 200;
    private const int MaxSteps = 64;

    /// <summary>Words that cannot be a field name without backticks.</summary>
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "FROM", "WHERE", "SELECT", "AND", "OR", "NOT", "IN", "IS", "BETWEEN", "AS", "BY", "THEN", "FIND", "WITHIN",
        "USING", "AGGREGATE", "ASC", "DESC",
    };

    private readonly string _text;
    private readonly IReadOnlyList<Token> _tokens;
    private readonly DiagnosticBag _diagnostics;
    private int _position;
    private int _depth;
    private int _steps;

    private Parser(string text, DiagnosticBag diagnostics)
    {
        _text = text;
        _tokens = Lexer.Tokenize(text, diagnostics);
        _diagnostics = diagnostics;
    }

    private Token Current => _tokens[_position];

    public static ParseResult Parse(string text)
    {
        var diagnostics = new DiagnosticBag(text);
        var parser = new Parser(text, diagnostics);
        return new ParseResult(parser.ReadQuery(), diagnostics.Items);
    }

    /// <summary>Parses a single expression, as used by virtual fields and pattern steps.</summary>
    public static (LdqlExpression? Expression, IReadOnlyList<LdqlDiagnostic> Diagnostics) ParseExpression(string text)
    {
        var diagnostics = new DiagnosticBag(text);
        var parser = new Parser(text, diagnostics);
        try
        {
            var expression = parser.ReadExpression();
            if (parser.Current.Kind != TokenKind.End)
            {
                parser.Fail($"{Describe(parser.Current)} is not expected here.");
            }

            return (expression, diagnostics.Items);
        }
        catch (SyntaxException)
        {
            return (null, diagnostics.Items);
        }
    }

    public static bool IsReserved(string word) => Reserved.Contains(word);

    // ---- Query and clauses -------------------------------------------------------------------------------------

    private LdqlQuery ReadQuery()
    {
        var start = Current.Span;
        IReadOnlyList<SourceName> sources = [];
        var clauses = new List<LdqlClause>();
        Recover(() =>
        {
            if (TryWord("FROM"))
            {
                sources = TryWord("all_sources") ? [] : ReadList(ReadSourceName);
            }
        });

        while (Current.Kind != TokenKind.End)
        {
            Recover(() =>
            {
                var first = Current;
                var syntax = ClauseTable.All.FirstOrDefault(c => first.IsWord(c.Keywords[0]));
                if (syntax is null)
                {
                    Fail($"{Describe(first)} is not expected here. A clause such as WHERE, GROUP BY or LIMIT was expected.");
                }

                foreach (var keyword in syntax!.Keywords)
                {
                    ExpectWord(keyword);
                }

                var clause = syntax.Parse(this);
                clauses.Add(clause with { Span = SpanFrom(first) });
                if (Current.Kind != TokenKind.End && !IsClauseWord(Current))
                {
                    Fail($"{Describe(Current)} is not expected here.");
                }
            });
        }

        return new LdqlQuery(sources, clauses) { Span = TextSpan.Between(start, Current.Span) };
    }

    private void Recover(Action read)
    {
        var before = _position;
        try
        {
            read();
        }
        catch (SyntaxException)
        {
            _depth = 0;
            _position = Math.Max(_position, Math.Min(before + 1, _tokens.Count - 1));
            while (Current.Kind != TokenKind.End && !IsClauseStart(_position) && !(IsClauseWord(Current) && IsFirstOnLine(Current)))
            {
                _position++;
            }
        }
    }

    private static bool IsClauseWord(Token token) => ClauseTable.All.Any(c => token.IsWord(c.Keywords[0]));

    private bool IsFirstOnLine(Token token)
    {
        var before = _text.AsSpan(0, token.Span.Start);
        return before[(before.LastIndexOf('\n') + 1)..].IsWhiteSpace();
    }

    /// <summary>True at the first keyword of a clause, but not at a field that has the same name.</summary>
    private bool IsClauseStart(int position)
    {
        var token = _tokens[position];
        if (token.Kind != TokenKind.Word || ClauseTable.All.FirstOrDefault(c => token.IsWord(c.Keywords[0])) is not { } clause)
        {
            return false;
        }

        var next = _tokens[Math.Min(position + 1, _tokens.Count - 1)];
        return clause.Keywords.Count > 1
            ? next.IsWord(clause.Keywords[1])
            : token.Text.ToUpperInvariant() switch
            {
                "LAST" => next.Kind is TokenKind.Duration or TokenKind.Number or TokenKind.End,
                "SINCE" => next.Kind is TokenKind.Text or TokenKind.End,
                "LIMIT" => next.Kind is TokenKind.Number or TokenKind.End,
                "LET" or "EXTRACT" => next.Kind is TokenKind.Word or TokenKind.QuotedName or TokenKind.End,
                _ => true,
            };
    }

    private SourceName ReadSourceName()
    {
        var token = Current;
        if (token.Kind == TokenKind.Text || token.Kind == TokenKind.QuotedName || (token.Kind == TokenKind.Word && !Reserved.Contains(token.Text)))
        {
            _position++;
            return new SourceName(token.Text) { Span = token.Span };
        }

        throw Failure($"A source name was expected, but found {Describe(token)}. Use all_sources or a name in quotes.");
    }

    internal SinceClause ReadSince() => new(ReadText("a time in quotes"), TryWord("UNTIL") ? ReadText("a time in quotes") : null);

    internal ExtractClause ReadExtract()
    {
        var name = ReadName("a name for the extracted value");
        ExpectWord("FROM");
        var field = ReadField();
        ExpectWord("USING");
        var method = TryWord("REGEX") ? ExtractMethod.Regex
            : TryWord("JSONPATH") ? ExtractMethod.JsonPath
            : throw Failure($"REGEX or JSONPATH was expected, but found {Describe(Current)}.");
        var span = Current.Span;
        return new ExtractClause(name, field, method, ReadText("the pattern in quotes")) { PatternSpan = span };
    }

    internal NamedExpression ReadAssignment()
    {
        var first = Current;
        var name = ReadName("a field name");
        ExpectSymbol("=");
        return new NamedExpression(ReadExpression(), name) { Span = SpanFrom(first) };
    }

    internal CorrelateClause ReadCorrelate() => new(ReadList(ReadField), TryWord("WITHIN") ? ReadDuration() : null);

    internal GroupClause ReadGroup() =>
        new(ReadList(ReadNamedExpression), TryWord("AGGREGATE") ? ReadList(ReadNamedExpression) : []);

    internal NamedExpression ReadNamedExpression()
    {
        var first = Current;
        var expression = ReadExpression();
        var name = TryWord("AS") ? ReadName("a name") : null;
        return new NamedExpression(expression, name) { Span = SpanFrom(first) };
    }

    internal OrderItem ReadOrderItem()
    {
        var first = Current;
        var expression = ReadExpression();
        var descending = TryWord("DESC");
        if (!descending)
        {
            TryWord("ASC");
        }

        return new OrderItem(expression, descending) { Span = SpanFrom(first) };
    }

    // ---- Sequences ---------------------------------------------------------------------------------------------

    internal SequenceClause ReadSequence()
    {
        _steps = 0;
        var by = ReadList(ReadField);
        TimeSpan? within = null;
        var tolerance = TimeSpan.Zero;
        var overlapping = false;
        var strict = false;
        while (true)
        {
            if (TryWord("WITHIN"))
            {
                within = ReadDuration();
            }
            else if (TryWord("TOLERANCE"))
            {
                tolerance = ReadDuration();
            }
            else if (TryWord("OVERLAPPING"))
            {
                overlapping = true;
            }
            else if (TryWord("STRICT"))
            {
                strict = true;
            }
            else
            {
                break;
            }
        }

        var steps = ReadSteps();
        ExpectWord("FIND");
        return new SequenceClause(by, steps, ReadFind())
        {
            Within = within, Tolerance = tolerance, Overlapping = overlapping, Strict = strict,
        };
    }

    private SequenceFind ReadFind()
    {
        var token = Current;
        if (token.Kind == TokenKind.Word)
        {
            foreach (var value in Enum.GetValues<SequenceFind>())
            {
                if (token.IsWord(Printer.Keyword(value)))
                {
                    _position++;
                    return value;
                }
            }
        }

        throw Failure($"One of {string.Join(", ", Enum.GetValues<SequenceFind>().Select(Printer.Keyword))} was expected, but found {Describe(token)}.");
    }

    private IReadOnlyList<SequenceStep> ReadSteps()
    {
        var steps = new List<SequenceStep>();
        do
        {
            steps.Add(ReadStep());
        }
        while (TryWord("THEN"));

        return steps;
    }

    private SequenceStep ReadStep()
    {
        var first = Current;
        using var _ = Nest();
        if (Current.IsWord("ALL") || Current.IsWord("ANY"))
        {
            var all = Current.IsWord("ALL");
            _position++;
            ExpectWord("OF");
            ExpectSymbol("(");
            var branches = ReadList(ReadSteps);
            ExpectSymbol(")");
            if (branches.Count < 2)
            {
                throw Failure("At least two branches are needed, separated by commas.", SpanFrom(first));
            }

            return all ? new AllOfStep(branches) { Span = SpanFrom(first) } : new AnyOfStep(branches) { Span = SpanFrom(first) };
        }

        var presence = TryWord("OPTIONAL") ? StepPresence.Optional : TryWord("NOT") ? StepPresence.Forbidden : StepPresence.Required;
        LdqlExpression condition;
        if (Current.Kind == TokenKind.Text)
        {
            // "text" is short for (message CONTAINS "text").
            var text = Current;
            _position++;
            condition = new BinaryExpression("CONTAINS",
                new FieldExpression(FieldPath.Parse("message")) { Span = text.Span }, new LiteralExpression(text.Value) { Span = text.Span }) { Span = text.Span };
        }
        else if (TrySymbol("("))
        {
            condition = ReadExpression();
            ExpectSymbol(")");
        }
        else
        {
            throw Failure($"An event was expected: text in quotes or a condition in parentheses, but found {Describe(Current)}.");
        }

        if (++_steps > MaxSteps)
        {
            throw Failure($"A sequence can have at most {MaxSteps} events.");
        }

        var name = TryWord("AS") ? ReadName("a name for the event") : null;
        int min = 1, max = 1;
        if (TryWord("REPEAT"))
        {
            min = ReadPositiveInteger();
            max = TryWord("TO") ? ReadPositiveInteger() : min;
            if (max < min)
            {
                throw Failure("The second number must not be smaller than the first.");
            }
        }

        var within = TryWord("WITHIN") ? ReadDuration() : (TimeSpan?)null;
        return new EventStep(condition)
        {
            Presence = presence, Name = name, MinCount = min, MaxCount = max, Within = within, Span = SpanFrom(first),
        };
    }

    // ---- Expressions -------------------------------------------------------------------------------------------

    internal LdqlExpression ReadExpression()
    {
        using var _ = Nest();
        var first = Current;
        var left = ReadAnd();
        while (TryWord("OR"))
        {
            left = new BinaryExpression("OR", left, ReadAnd()) { Span = SpanFrom(first) };
        }

        return left;
    }

    private LdqlExpression ReadAnd()
    {
        var first = Current;
        var left = ReadNot();
        while (TryWord("AND"))
        {
            left = new BinaryExpression("AND", left, ReadNot()) { Span = SpanFrom(first) };
        }

        return left;
    }

    private LdqlExpression ReadNot()
    {
        using var _ = Nest();
        var first = Current;
        return TryWord("NOT") ? new NotExpression(ReadNot()) { Span = SpanFrom(first) } : ReadComparison();
    }

    private LdqlExpression ReadComparison()
    {
        var first = Current;
        var left = ReadBinary(OperatorLevel.Sum);
        if (TryWord("IS"))
        {
            var negated = TryWord("NOT");
            ExpectWord("NULL");
            return Negate(new IsNullExpression(left) { Span = SpanFrom(first) }, negated);
        }

        var not = Current.IsWord("NOT");
        if (not)
        {
            _position++;
        }

        if (TryWord("IN"))
        {
            ExpectSymbol("(");
            var items = ReadList(ReadExpression);
            ExpectSymbol(")");
            return Negate(new InExpression(left, items) { Span = SpanFrom(first) }, not);
        }

        if (TryWord("BETWEEN"))
        {
            var low = ReadBinary(OperatorLevel.Sum);
            ExpectWord("AND");
            return Negate(new BetweenExpression(left, low, ReadBinary(OperatorLevel.Sum)) { Span = SpanFrom(first) }, not);
        }

        if (TryOperator(OperatorLevel.Comparison) is not { } op)
        {
            return not ? throw Failure($"An operator such as IN, BETWEEN or CONTAINS was expected after NOT, but found {Describe(Current)}.") : left;
        }

        if (not && !char.IsLetter(op[0]))
        {
            throw Failure($"NOT cannot be combined with {op}.");
        }

        return Negate(new BinaryExpression(op, left, ReadBinary(OperatorLevel.Sum)) { Span = SpanFrom(first) }, not);

        LdqlExpression Negate(LdqlExpression expression, bool negated) =>
            negated ? new NotExpression(expression) { Span = expression.Span } : expression;
    }

    private LdqlExpression ReadBinary(OperatorLevel level)
    {
        var first = Current;
        LdqlExpression Operand() => level == OperatorLevel.Product ? ReadUnary() : ReadBinary(level + 1);
        var left = Operand();
        while (TryOperator(level) is { } op)
        {
            left = new BinaryExpression(op, left, Operand()) { Span = SpanFrom(first) };
        }

        return left;
    }

    private LdqlExpression ReadUnary()
    {
        using var _ = Nest();
        var first = Current;
        if (!TrySymbol("-"))
        {
            return ReadPrimary();
        }

        return ReadUnary() switch
        {
            LiteralExpression { Value: long l } => new LiteralExpression(-l) { Span = SpanFrom(first) },
            LiteralExpression { Value: double d } => new LiteralExpression(-d) { Span = SpanFrom(first) },
            var operand => new NegateExpression(operand) { Span = SpanFrom(first) },
        };
    }

    private LdqlExpression ReadPrimary()
    {
        var token = Current;
        switch (token.Kind)
        {
            case TokenKind.Text or TokenKind.Number or TokenKind.Duration:
                _position++;
                return new LiteralExpression(token.Value) { Span = token.Span };
            case TokenKind.Symbol when TrySymbol("("):
                var inner = ReadExpression();
                ExpectSymbol(")");
                return inner;
            case TokenKind.Word when token.IsWord("TRUE") || token.IsWord("FALSE"):
                _position++;
                return new LiteralExpression(token.IsWord("TRUE")) { Span = token.Span };
            case TokenKind.Word when token.IsWord("NULL"):
                _position++;
                return new LiteralExpression(null) { Span = token.Span };
            case TokenKind.Word when _tokens[_position + 1].IsSymbol("(") && !Reserved.Contains(token.Text):
                _position += 2;
                var arguments = Current.IsSymbol(")") ? [] : ReadList(ReadExpression);
                ExpectSymbol(")");
                return new CallExpression(token.Text, arguments) { Span = SpanFrom(token) };
            default:
                return ReadField();
        }
    }

    internal FieldExpression ReadField()
    {
        var first = Current;
        var segments = new List<FieldPathSegment> { new(ReadName("a field"), 0) };
        while (true)
        {
            if (TrySymbol("."))
            {
                // After a dot any word is a name, including keywords.
                var token = Current;
                if (token.Kind is not (TokenKind.Word or TokenKind.QuotedName))
                {
                    throw Failure($"A name was expected after the dot, but found {Describe(token)}.");
                }

                _position++;
                segments.Add(new(token.Text, 0));
            }
            else if (TrySymbol("["))
            {
                if (Current is not { Kind: TokenKind.Number, Value: long and >= 0 and <= int.MaxValue })
                {
                    throw Failure($"An index was expected, but found {Describe(Current)}.");
                }

                segments.Add(new(null, (int)(long)Current.Value!));
                _position++;
                ExpectSymbol("]");
            }
            else
            {
                return new FieldExpression(new FieldPath(segments)) { Span = SpanFrom(first) };
            }
        }
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------

    internal IReadOnlyList<T> ReadList<T>(Func<T> read)
    {
        var items = new List<T> { read() };
        while (TrySymbol(","))
        {
            items.Add(read());
        }

        return items;
    }

    internal TimeSpan ReadDuration()
    {
        if (Current.Kind == TokenKind.Duration)
        {
            return (TimeSpan)_tokens[_position++].Value!;
        }

        throw Failure($"A duration such as 30s, 5m or 24h was expected, but found {Describe(Current)}.");
    }

    internal int ReadPositiveInteger()
    {
        if (Current is { Kind: TokenKind.Number, Value: long value and > 0 and <= int.MaxValue })
        {
            _position++;
            return (int)value;
        }

        throw Failure($"A whole number greater than zero was expected, but found {Describe(Current)}.");
    }

    private string ReadText(string expected) => Current.Kind == TokenKind.Text
        ? _tokens[_position++].Text
        : throw Failure($"Expected {expected}, but found {Describe(Current)}.");

    private string ReadName(string expected)
    {
        var token = Current;
        if (token.Kind == TokenKind.QuotedName || (token.Kind == TokenKind.Word && !Reserved.Contains(token.Text) && !IsTwoWordClause()))
        {
            _position++;
            return token.Text;
        }

        throw Failure($"Expected {expected}, but found {Describe(token)}.");

        bool IsTwoWordClause() => _tokens[_position + 1].IsWord("BY") && IsClauseStart(_position);
    }

    private string? TryOperator(OperatorLevel level)
    {
        foreach (var op in OperatorTable.All)
        {
            if (op.Level != level)
            {
                continue;
            }

            var matches = true;
            for (var i = 0; i < op.Words.Count && matches; i++)
            {
                var token = _tokens[Math.Min(_position + i, _tokens.Count - 1)];
                matches = token.IsWord(op.Words[i]) || token.IsSymbol(op.Words[i]);
            }

            if (matches)
            {
                _position += op.Words.Count;
                return op.Name;
            }
        }

        return null;
    }

    private bool TryWord(string word)
    {
        if (!Current.IsWord(word))
        {
            return false;
        }

        _position++;
        return true;
    }

    private bool TrySymbol(string symbol)
    {
        if (!Current.IsSymbol(symbol))
        {
            return false;
        }

        _position++;
        return true;
    }

    private void ExpectWord(string word)
    {
        if (!TryWord(word))
        {
            Fail($"{word} was expected, but found {Describe(Current)}.");
        }
    }

    private void ExpectSymbol(string symbol)
    {
        if (!TrySymbol(symbol))
        {
            Fail($"'{symbol}' was expected, but found {Describe(Current)}.");
        }
    }

    private TextSpan SpanFrom(Token first) => TextSpan.Between(first.Span, _tokens[Math.Max(0, _position - 1)].Span);

    private NestingScope Nest() => ++_depth > MaxDepth ? throw Failure("The query is nested too deeply.") : new NestingScope(this);

    private void Fail(string message) => throw Failure(message);

    private SyntaxException Failure(string message, TextSpan? span = null)
    {
        _diagnostics.Error(span ?? Current.Span, message);
        return new SyntaxException();
    }

    private static string Describe(Token token) => token.Kind switch
    {
        TokenKind.End => "the end of the query",
        TokenKind.Text => $"\"{token.Text}\"",
        _ => $"'{token.Text}'",
    };

    private readonly struct NestingScope(Parser parser) : IDisposable
    {
        public void Dispose() => parser._depth--;
    }

    private sealed class SyntaxException : Exception;
}
