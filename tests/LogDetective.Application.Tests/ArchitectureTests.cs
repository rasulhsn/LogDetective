using System.Reflection;
using System.Text.RegularExpressions;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Tests;

/// <summary>Keeps the module boundaries of docs/platform/architecture.md.</summary>
public partial class ArchitectureTests
{
    [Fact]
    public void Domain_references_only_the_framework() =>
        Assert.All(typeof(LogEntry).Assembly.GetReferencedAssemblies(), a => Assert.StartsWith("System", a.Name));

    [Fact]
    public void Application_does_not_reference_infrastructure_or_wpf() =>
        Assert.DoesNotContain(typeof(LdqlEngine).Assembly.GetReferencedAssemblies(),
            a => a.Name is "PresentationFramework" or "WindowsBase" or "LogDetective.Infrastructure" or "LogDetective" || a.Name!.Contains("Sql"));

    [Theory]
    [InlineData("Ldql/Syntax", "LogDetective.Application.Ldql.Semantics")]
    [InlineData("Ldql/Syntax", "LogDetective.Application.Ldql.Execution")]
    [InlineData("Sequences", "LogDetective.Application.Ldql")]
    [InlineData("Fields", "LogDetective.Application.Ldql")]
    [InlineData("Relationships", "LogDetective.Application.Detection")]
    [InlineData("Relationships", "LogDetective.Application.Visualization")]
    [InlineData("Tracing", "LogDetective.Application.Visualization")]
    [InlineData("Relationships", "LogDetective.Application.Clocks")]
    [InlineData("Clocks", "LogDetective.Application.Visualization")]
    [InlineData("Clocks", "LogDetective.Application.Reporting")]
    [InlineData("Fields", "LogDetective.Application.Relationships")]
    [InlineData("Visualization", "LogDetective.Application.Reporting")]
    [InlineData("Detection", "LogDetective.Application.Reporting")]
    [InlineData("Quality", "LogDetective.Application.Reporting")]
    [InlineData("Quality", "LogDetective.Application.Visualization")]
    [InlineData("Detection", "LogDetective.Application.Quality")]
    [InlineData("Clocks", "LogDetective.Application.Quality")]
    [InlineData("Relationships", "LogDetective.Application.Quality")]
    [InlineData("Fields", "LogDetective.Application.Quality")]
    [InlineData("Masking", "LogDetective.Application.Quality")]
    [InlineData("Queries", "LogDetective.Application.Quality")]
    [InlineData("Remote", "LogDetective.Application.Queries")]
    [InlineData("Remote", "LogDetective.Application.Workspaces")]
    [InlineData("Sources", "LogDetective.Application.Remote")]
    public void Lower_layers_do_not_import_higher_ones(string folder, string forbidden)
    {
        var files = Directory.GetFiles(Path.Combine(SourceRoot(), "LogDetective.Application", folder), "*.cs", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        Assert.All(files, f => Assert.DoesNotContain(UsingRegex().Matches(File.ReadAllText(f)), m => m.Groups[1].Value.StartsWith(forbidden, StringComparison.Ordinal)));
    }

    [Fact]
    public void View_models_do_not_use_connectors_or_storage_directly()
    {
        var files = Directory.GetFiles(Path.Combine(SourceRoot(), "LogDetective.Desktop", "ViewModels"), "*.cs", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        Assert.All(files, f => Assert.DoesNotContain(UsingRegex().Matches(File.ReadAllText(f)), m => m.Groups[1].Value.StartsWith("LogDetective.Infrastructure", StringComparison.Ordinal)));
    }

    private static string SourceRoot()
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory!.FullName, "src");
    }

    [GeneratedRegex(@"^using ([\w.]+);", RegexOptions.Multiline)]
    private static partial Regex UsingRegex();
}
