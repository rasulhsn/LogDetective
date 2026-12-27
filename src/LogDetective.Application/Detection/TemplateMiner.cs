using LogDetective.Domain.Logs;

namespace LogDetective.Application.Detection;

/// <summary>A message pattern: the constant words of similar messages, with <c>&lt;*&gt;</c> for the parts that vary.</summary>
public sealed class LogTemplate
{
    internal string[] Tokens = [];

    public string Text => string.Join(' ', Tokens);

    public long Count { get; internal set; }

    public long Errors { get; internal set; }

    public DateTimeOffset? FirstSeen { get; internal set; }

    public DateTimeOffset? LastSeen { get; internal set; }

    public SortedSet<string> Services { get; } = new(StringComparer.OrdinalIgnoreCase);

    public required LogEntry Example { get; init; }
}

/// <summary>
/// Discovers message patterns with the Drain algorithm (He et al., 2017): a tree of fixed depth by length and first
/// words, then the most similar pattern in the leaf. One pass, no training, and a bounded number of patterns.
/// </summary>
public sealed class TemplateMiner(double similarity = 0.6, int maxTemplates = 10_000)
{
    public const string Wildcard = "<*>";
    private const int PrefixTokens = 2;
    private const int MaxChildren = 100;
    private const int MaxTokens = 200;

    private readonly Dictionary<int, Node> _roots = [];
    private readonly List<LogTemplate> _templates = [];

    public IReadOnlyList<LogTemplate> Templates => _templates;

    /// <summary>Messages that were not assigned because the limit of patterns was reached.</summary>
    public long Unassigned { get; private set; }

    public LogTemplate? Add(LogEntry entry)
    {
        var tokens = Tokenize(entry.Body);
        var leaf = FindLeaf(tokens);
        LogTemplate? best = null;
        var bestScore = -1.0;
        foreach (var template in leaf.Templates)
        {
            var score = Similarity(template.Tokens, tokens);
            if (score > bestScore)
            {
                (best, bestScore) = (template, score);
            }
        }

        if (best is null || bestScore < similarity)
        {
            if (_templates.Count >= maxTemplates)
            {
                Unassigned++;
                return null;
            }

            best = new LogTemplate { Tokens = tokens, Example = entry };
            leaf.Templates.Add(best);
            _templates.Add(best);
        }
        else
        {
            for (var i = 0; i < tokens.Length; i++)
            {
                if (best.Tokens[i] != tokens[i])
                {
                    best.Tokens[i] = Wildcard;
                }
            }
        }

        best.Count++;
        best.Errors += DetectionInput.IsError(entry) ? 1 : 0;
        best.Services.Add(DetectionInput.ServiceOf(entry));
        if (entry.Timestamp is { } time)
        {
            best.FirstSeen = best.FirstSeen is null || time < best.FirstSeen ? time : best.FirstSeen;
            best.LastSeen = best.LastSeen is null || time > best.LastSeen ? time : best.LastSeen;
        }

        return best;
    }

    /// <summary>Words of the first line. A word with a digit is a value in almost every message, so it starts as a wildcard.</summary>
    private static string[] Tokenize(string body)
    {
        var end = body.AsSpan().IndexOfAny('\r', '\n');
        var tokens = (end < 0 ? body : body[..end]).Split((char[]?)null, MaxTokens + 1, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length > MaxTokens)
        {
            tokens[MaxTokens] = Wildcard;
        }

        for (var i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].AsSpan().IndexOfAnyInRange('0', '9') >= 0)
            {
                // "id=42," keeps its name: "id=<*>".
                var separator = tokens[i].AsSpan().IndexOfAny('=', ':');
                tokens[i] = separator > 0 && tokens[i].AsSpan(0, separator).IndexOfAnyInRange('0', '9') < 0 ? tokens[i][..(separator + 1)] + Wildcard : Wildcard;
            }
        }

        return tokens;
    }

    private Node FindLeaf(string[] tokens)
    {
        if (!_roots.TryGetValue(tokens.Length, out var node))
        {
            _roots[tokens.Length] = node = new Node();
        }

        for (var i = 0; i < Math.Min(PrefixTokens, tokens.Length); i++)
        {
            var key = tokens[i];
            if (!node.Children.TryGetValue(key, out var child))
            {
                // Too many different words at one place mean that the place is a value.
                key = node.Children.Count >= MaxChildren ? Wildcard : key;
                if (!node.Children.TryGetValue(key, out child))
                {
                    node.Children[key] = child = new Node();
                }
            }

            node = child;
        }

        return node;
    }

    private static double Similarity(string[] template, string[] tokens)
    {
        // Places that are known to vary say nothing about whether two messages have the same shape.
        var (same, constant) = (0, 0);
        for (var i = 0; i < tokens.Length; i++)
        {
            if (template[i] != Wildcard)
            {
                constant++;
                same += template[i] == tokens[i] ? 1 : 0;
            }
        }

        return constant == 0 ? 1 : (double)same / constant;
    }

    private sealed class Node
    {
        public Dictionary<string, Node> Children { get; } = new(StringComparer.Ordinal);

        public List<LogTemplate> Templates { get; } = [];
    }
}
