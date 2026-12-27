using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Ldql.Syntax;

namespace LogDetective.Desktop.ViewModels.Builder;

public sealed partial class SourceChoice(string name) : EditNode
{
    public string Name { get; } = name;

    [ObservableProperty] private bool isIncluded;
}

/// <summary>
/// The visual query builder. It edits the syntax tree and writes it with the language's own printer, so the text editor
/// and the builder always describe the same query and share all validation.
/// </summary>
public sealed partial class QueryBuilderViewModel : EditNode
{
    private bool _loading;

    public QueryBuilderViewModel()
    {
        Clauses = new EditList<ClauseViewModel>(this);
        Sources = new EditList<SourceChoice>(this);
        Changed += (_, _) => Publish();
    }

    /// <summary>The query text after a change. Not raised while a step is incomplete.</summary>
    public event EventHandler<string>? TextChanged;

    public EditList<ClauseViewModel> Clauses { get; }

    public EditList<SourceChoice> Sources { get; }

    public IReadOnlyList<ClauseSyntax> ClauseTypes => ClauseTable.All;

    /// <summary>Shows a query. The text must be free of syntax errors.</summary>
    public void Load(LdqlQuery query, IReadOnlyList<string> sourceNames)
    {
        _loading = true;
        try
        {
            var names = sourceNames.Union(query.Sources.Select(s => s.Name), StringComparer.OrdinalIgnoreCase);
            Sources.Reset(names.Select(n => new SourceChoice(n) { IsIncluded = query.Sources.Any(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) }));
            Clauses.Reset(query.Clauses.Select(ClauseViewModel.From));
            Error = null;
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>The query, or null when a step is not valid. Each such step shows the reason.</summary>
    public LdqlQuery? Build()
    {
        var clauses = new List<LdqlClause>();
        var valid = true;
        foreach (var clause in Clauses)
        {
            try
            {
                clauses.Add(clause.ToClause());
                clause.Error = null;
            }
            catch (FormatException ex)
            {
                clause.Error = ex.Message;
                valid = false;
            }
        }

        return valid ? new LdqlQuery(Sources.Where(s => s.IsIncluded).Select(s => new SourceName(s.Name)).ToList(), clauses) : null;
    }

    [RelayCommand]
    private void AddClause(ClauseSyntax? syntax)
    {
        if (syntax is not null)
        {
            Clauses.Add(ClauseViewModel.From(Parser.Parse(syntax.Template).Query.Clauses[0]));
        }
    }

    private void Publish()
    {
        if (_loading)
        {
            return;
        }

        var query = Build();
        Error = query is null ? "The query text is updated when every step is complete." : null;
        if (query is not null)
        {
            TextChanged?.Invoke(this, Printer.Print(query));
        }
    }
}
