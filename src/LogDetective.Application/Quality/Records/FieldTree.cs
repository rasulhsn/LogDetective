using System.Collections.Concurrent;
using LogDetective.Application.Fields;
using LogDetective.Application.Masking;

namespace LogDetective.Application.Quality.Records;

/// <summary>How the words of a field name are joined.</summary>
public enum NameStyle
{
    /// <summary>One lower-case word fits every style.</summary>
    Neutral = 0,
    CamelCase,
    PascalCase,
    SnakeCase,
    KebabCase,
    UpperCase,
}

/// <summary>One field path of the logs, such as <c>http.request.method</c>. There is one instance per path.</summary>
public sealed class FieldNode
{
    private readonly ConcurrentDictionary<string, FieldNode> _children = new(StringComparer.Ordinal);

    internal FieldNode(int id, string name, FieldNode? parent, FieldRole role, int rank, int expected, SensitiveKind? sensitive)
    {
        Id = id;
        Name = name;
        Parent = parent;
        Path = parent is null or { Id: 0 } ? name : $"{parent.Path}.{name}";
        Depth = parent is null ? 0 : parent.Depth + 1;
        Role = role;
        Rank = rank;
        Expected = expected;
        Sensitive = sensitive;
        Style = StyleOf(name);
        Lookup = _children.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    public int Id { get; }

    public string Name { get; }

    public string Path { get; }

    /// <summary>1 for a field of the record itself.</summary>
    public int Depth { get; }

    public FieldNode? Parent { get; }

    public FieldRole Role { get; }

    public NameStyle Style { get; }

    /// <summary>Set when the name says that the value is confidential, so no example of it may be shown.</summary>
    public SensitiveKind? Sensitive { get; }

    internal int Rank { get; }

    /// <summary>Position in the expected fields of the profile, or -1.</summary>
    internal int Expected { get; }

    internal ConcurrentDictionary<string, FieldNode>.AlternateLookup<ReadOnlySpan<char>> Lookup { get; }

    internal ConcurrentDictionary<string, FieldNode> Children => _children;

    /// <summary>Names with a dot or a leading sign are names of a convention and are not compared with others.</summary>
    private static NameStyle StyleOf(string name)
    {
        if (name.Length == 0 || !char.IsAsciiLetter(name[0]) || name.Contains('.'))
        {
            return NameStyle.Neutral;
        }

        if (name.Contains('_'))
        {
            return name.Any(char.IsAsciiLetterLower) ? NameStyle.SnakeCase : NameStyle.UpperCase;
        }

        if (name.Contains('-'))
        {
            return NameStyle.KebabCase;
        }

        return char.IsAsciiLetterUpper(name[0]) ? NameStyle.PascalCase : name.Any(char.IsAsciiLetterUpper) ? NameStyle.CamelCase : NameStyle.Neutral;
    }
}

/// <summary>
/// Every field path that was seen, shared by all threads of one analysis. The number of paths is limited, because logs that
/// use values as field names would otherwise need memory without end.
/// </summary>
internal sealed class FieldTree
{
    private const int MaxNodes = 10_000;

    /// <summary>Objects that only group the real fields. Their members are known by their own name.</summary>
    private static readonly HashSet<string> Wrappers = new(FieldNameComparer.Instance) { "Properties", "fields", "attributes", "labels", "resource", "State", "Scope", "context", "mdc", "extra", "data" };

    private readonly Dictionary<string, (FieldRole Role, int Rank)> _roles;
    private readonly IReadOnlyList<string> _expected;
    private readonly SensitiveValueScanner _scanner;
    private int _count;

    /// <param name="expected">Names of expected fields without a role of their own, at most 64.</param>
    public FieldTree(IReadOnlyDictionary<string, IReadOnlyList<string>> aliases, IReadOnlyList<string> expected, SensitiveValueScanner scanner)
    {
        _roles = FieldRoles.Index(aliases);
        _expected = expected;
        _scanner = scanner;
        Root = new FieldNode(0, string.Empty, null, FieldRole.None, 0, -1, null);
    }

    public FieldNode Root { get; }

    /// <summary>More paths were seen than are kept.</summary>
    public bool IsFull => Volatile.Read(ref _count) >= MaxNodes;

    /// <summary>The node of a member, or null when the limit is reached.</summary>
    public FieldNode? Child(FieldNode parent, ReadOnlySpan<char> name)
    {
        if (parent.Lookup.TryGetValue(name, out var node))
        {
            return node;
        }

        if (IsFull || name.Length > 200)
        {
            return null;
        }

        var text = name.ToString();
        return parent.Children.GetOrAdd(text, static (key, state) => state.Tree.Create(state.Parent, key), (Tree: this, Parent: parent));
    }

    private FieldNode Create(FieldNode parent, string name)
    {
        var path = parent.Id == 0 ? name : $"{parent.Path}.{name}";
        var (role, rank) = _roles.GetValueOrDefault(path);
        for (var node = parent; role == FieldRole.None && node.Id != 0; node = node.Parent!)
        {
            // Properties.RequestPath is known as RequestPath.
            if (Wrappers.Contains(node.Name))
            {
                (role, rank) = _roles.GetValueOrDefault(path[(node.Path.Length + 1)..]);
            }
        }

        var expected = -1;
        for (var i = 0; i < _expected.Count; i++)
        {
            if (FieldNames.AreEqual(_expected[i], path) || FieldNames.AreEqual(_expected[i], name))
            {
                expected = i;
                break;
            }
        }

        return new FieldNode(Interlocked.Increment(ref _count), name, parent, role, rank, expected, _scanner.KindOfField(name));
    }
}
