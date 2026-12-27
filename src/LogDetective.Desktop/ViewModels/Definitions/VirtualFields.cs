using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using LogDetective.Application.Definitions;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Ldql.Semantics;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Fields;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Desktop.ViewModels.Definitions;

public sealed class VirtualFieldsViewModel(WorkspaceSession session, IDialogService dialogs, DefinitionValidator validator, RecordExpressions expressions, ResultsStore results)
    : DefinitionListViewModel<VirtualField, VirtualFieldItem>(session, dialogs)
{
    private const int PreviewRecords = 30;

    public override string Title => "Virtual fields";

    public override string Help => "Fields that are calculated from others when a query reads them. Use them in LDQL and in rules like any other field.";

    protected override string Kind => "virtual-fields";

    protected override IReadOnlyList<VirtualField> Read(Workspace workspace) => workspace.VirtualFields;

    protected override Workspace Write(Workspace workspace, IReadOnlyList<VirtualField> items) => workspace with { VirtualFields = items };

    protected override string IdOf(VirtualField item) => item.Id;

    protected override VirtualField CreateNew(string id) => new() { Id = id, Name = "order_number", Expression = """regex_extract(message, "order (\\w+)")""" };

    // Names must be unique and cannot contain spaces.
    protected override VirtualField Copy(VirtualField item, string id, string? name = null) => item with { Id = id, Name = name is null ? item.Name : item.Name + "_copy" };

    protected override VirtualFieldItem Edit(VirtualField item) => new(item, Preview);

    protected override IReadOnlyList<string> Validate(VirtualField item) => validator.Validate(item, [.. Session.Workspace.VirtualFields.Where(f => f.Id != item.Id), item]);

    private IReadOnlyList<FieldSample> Preview(VirtualField field)
    {
        IReadOnlyList<VirtualField> all = [.. Session.Workspace.VirtualFields.Where(f => f.Id != field.Id), field];
        var read = expressions.Compile(field.Expression, Session.Workspace.Sources.ToDictionary(s => s.Id, s => s.Name), all);
        return results.Entries.Take(PreviewRecords).Select(e => new FieldSample(Values.ToText(read(e)) ?? "(no value)", e.Body)).ToList();
    }
}

public sealed record FieldSample(string Value, string Message);

public sealed partial class VirtualFieldItem : DefinitionItem<VirtualField>
{
    private readonly Func<VirtualField, IReadOnlyList<FieldSample>> _read;
    private readonly Debounce _preview = new(TimeSpan.FromMilliseconds(300));

    public VirtualFieldItem(VirtualField field, Func<VirtualField, IReadOnlyList<FieldSample>> read) : base(field.Id, field.Name, field.Description, field.IsEnabled)
    {
        _read = read;
        expression = field.Expression;
        Changed += (_, _) => _preview.Run(ShowPreview);
        ShowPreview();
    }

    public override string Summary => Expression;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private string expression;

    [ObservableProperty] private string? previewStatus;

    public ObservableCollection<FieldSample> Samples { get; } = [];

    protected override bool IsEdit(string? propertyName) => base.IsEdit(propertyName) && propertyName is not nameof(PreviewStatus);

    public override VirtualField ToDefinition() => new() { Id = Id, Name = Name.Trim(), Expression = Expression.Trim(), Description = DescriptionOrNull, IsEnabled = IsEnabled };

    private void ShowPreview()
    {
        Samples.Clear();
        try
        {
            foreach (var sample in _read(ToDefinition()))
            {
                Samples.Add(sample);
            }

            PreviewStatus = Samples.Count == 0 ? "Run a search in the Log Explorer to try the field on its records." : null;
        }
        catch (FormatException ex)
        {
            PreviewStatus = ex.Message;
        }
    }
}
