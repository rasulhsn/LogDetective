using System.Net;
using System.Text.RegularExpressions;
using LogDetective.Application.Definitions;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Masking;
using LogDetective.Application.Queries;
using LogDetective.Application.Sources;
using Microsoft.Extensions.Logging.Abstractions;

namespace LogDetective.Application.Tests;

/// <summary>The documentation and the website must not promise what does not exist: queries, links, pictures and code.</summary>
public sealed partial class DocumentationTests
{
    internal static readonly string Root = FindRoot();

    public static TheoryData<string> Documents()
    {
        var files = new[] { "docs", "tests/environments", ".github" }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(Root, folder), "*", SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles(Root, "*.md"))
            .Where(file => Path.GetExtension(file) is ".md" or ".html")
            .Select(file => Path.GetRelativePath(Root, file).Replace('\\', '/'));
        return new TheoryData<string>(files);
    }

    [Theory]
    [MemberData(nameof(Documents))]
    public void Links_and_pictures_exist(string document)
    {
        var text = WithoutCode(Read(document));
        var links = document.EndsWith(".md", StringComparison.Ordinal)
            ? MarkdownLink().Matches(text).Concat(HtmlLink().Matches(text))
            : HtmlLink().Matches(text);
        var broken = links.Select(m => m.Groups["target"].Value).Where(target => !Exists(document, WebUtility.HtmlDecode(target))).Distinct();
        Assert.Empty(broken);
    }

    [Theory]
    [MemberData(nameof(Documents))]
    public void Queries_are_valid(string document)
    {
        var connector = new FakeConnector(FakeConnector.DefaultProviderId, (id, _, ct) => FakeConnector.Generate(id, 0, cancellationToken: ct));
        var masker = new SensitiveDataMasker();
        var orchestrator = new QueryOrchestrator(new ConnectorRegistry([connector]), new QueryPlanner(), new QueryExecutionOptions(), masker, NullLogger<QueryOrchestrator>.Instance);
        var engine = new LdqlEngine(orchestrator, new WorkspaceDefinitions(), masker, TimeProvider.System);
        foreach (var query in Queries(document))
        {
            var analysis = engine.Analyze(query, [TestData.Source("app")]);
            Assert.True(analysis.IsValid, query + "\n" + string.Join("\n", analysis.Diagnostics));
        }
    }

    [Fact]
    public void Code_of_the_plugin_guide_is_the_code_of_the_sample()
    {
        var examples = SampleCode().Matches(Read("docs/extending.md"));
        Assert.NotEmpty(examples);
        Assert.All(examples, example => Assert.Contains(example.Groups["code"].Value, Read(example.Groups["file"].Value), StringComparison.Ordinal));
    }

    private static IEnumerable<string> Queries(string document) => document.EndsWith(".md", StringComparison.Ordinal)
        ? MarkdownQuery().Matches(Read(document)).Select(m => m.Groups["query"].Value)
        : HtmlQuery().Matches(Read(document)).Select(m => WebUtility.HtmlDecode(HtmlTag().Replace(m.Groups["query"].Value, string.Empty)));

    private static bool Exists(string document, string target)
    {
        if (target.Contains(':', StringComparison.Ordinal))
        {
            // Pages of other sites are not requested by a test.
            return true;
        }

        var parts = target.Split('#');
        var file = parts[0].Length == 0 ? document : Path.GetRelativePath(Root, Path.Combine(Root, Path.GetDirectoryName(document)!, parts[0])).Replace('\\', '/');
        var path = Path.Combine(Root, file);
        return parts.Length == 1 ? File.Exists(path) || Directory.Exists(path) : File.Exists(path) && Anchors(file).Contains(parts[1]);
    }

    private static HashSet<string> Anchors(string document) => document.EndsWith(".html", StringComparison.Ordinal)
        ? [.. HtmlId().Matches(Read(document)).Select(m => m.Groups["id"].Value)]
        : [.. Heading().Matches(WithoutCode(Read(document))).Select(m => NotInAnchor().Replace(m.Groups["text"].Value.Trim().ToLowerInvariant(), string.Empty).Replace(' ', '-'))];

    private static string Read(string document) => File.ReadAllText(Path.Combine(Root, document)).ReplaceLineEndings("\n");

    private static string WithoutCode(string text) => CodeBlock().Replace(text, string.Empty);

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "LogDetective.sln")))
        {
            directory = directory.Parent ?? throw new InvalidOperationException("The repository was not found.");
        }

        return directory.FullName;
    }

    [GeneratedRegex(@"\]\((?<target>[^)\s]+)\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex("""\b(?:href|src|srcset|data-full)="(?<target>[^"]+)"?""")]
    private static partial Regex HtmlLink();

    [GeneratedRegex("""\bid="(?<id>[^"]+)"?""")]
    private static partial Regex HtmlId();

    [GeneratedRegex(@"^#+ (?<text>.+)$", RegexOptions.Multiline)]
    private static partial Regex Heading();

    [GeneratedRegex(@"[^\w\- ]")]
    private static partial Regex NotInAnchor();

    [GeneratedRegex(@"^ *```.*?^ *```", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex CodeBlock();

    [GeneratedRegex(@"^```sql\n(?<query>.*?)^```", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex MarkdownQuery();

    [GeneratedRegex("""<code class="ldql">(?<query>.*?)</code>""", RegexOptions.Singleline)]
    private static partial Regex HtmlQuery();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"<!-- (?<file>samples/\S+) -->\n```csharp\n(?<code>.*?)```", RegexOptions.Singleline)]
    private static partial Regex SampleCode();
}
