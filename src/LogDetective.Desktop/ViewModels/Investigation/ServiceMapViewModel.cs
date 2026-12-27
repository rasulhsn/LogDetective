using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Fields;
using LogDetective.Application.Relationships;
using LogDetective.Application.Visualization;
using LogDetective.Desktop.Converters;
using LogDetective.Desktop.Controls.Charts;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Relationships;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Desktop.ViewModels.Investigation;

/// <summary>A measure that decides the size or colour of a node.</summary>
/// <param name="Read">Null when the logs do not contain the value.</param>
/// <param name="Thresholds">Values from which a node is shown as a warning and as an error.</param>
public sealed record NodeMeasure(string Id, string Name, Func<ServiceNode, double?> Read, Func<double, string> Format, (double Warning, double Error)? Thresholds = null)
{
    public static readonly IReadOnlyList<NodeMeasure> All =
    [
        new("records", "Records", n => n.Records, v => CountedConverter.Of((long)v, "record")),
        new("errors", "Errors", n => n.Errors, v => CountedConverter.Of((long)v, "error"), (1, 10)),
        new("error-rate", "Share of errors", n => n.ErrorRate, v => $"{v:P0} errors", (0.01, 0.1)),
        new("latency", "Latency (95%)", n => n.Latency?.TotalMilliseconds, v => DurationText.Humanize(TimeSpan.FromMilliseconds(v)), (500, 2000)),
    ];

    public static NodeMeasure Find(string? id, string fallback) => All.FirstOrDefault(m => m.Id == id) ?? All.First(m => m.Id == fallback);
}

/// <summary>The service map with its layout, measures, groups and highlighting. Preferences are kept in the workspace.</summary>
public sealed partial class ServiceMapViewModel : ObservableObject
{
    private readonly WorkspaceSession _session;
    private IReadOnlyList<Transaction> _transactions = [];
    private IReadOnlySet<string> _active = new HashSet<string>();
    private bool _loading;
    private readonly LatestResult _building = new();

    public ServiceMapViewModel(WorkspaceSession session)
    {
        _session = session;
        session.WorkspaceSwitched += (_, _) => LoadPreferences();
        LoadPreferences();
    }

    public IReadOnlyList<GraphLayout> Layouts => GraphLayout.All;

    public IReadOnlyList<NodeMeasure> Measures => NodeMeasure.All;

    [ObservableProperty] private GraphLayout layout = GraphLayout.All[0];
    [ObservableProperty] private NodeMeasure sizeBy = NodeMeasure.All[0];
    [ObservableProperty] private NodeMeasure colorBy = NodeMeasure.All[2];
    [ObservableProperty] private bool showInferred = true;
    [ObservableProperty] private bool is3D;
    [ObservableProperty] private Camera camera = Camera.Flat;
    [ObservableProperty] private string search = string.Empty;

    [ObservableProperty] private ServiceMap map = ServiceMap.Empty;
    [ObservableProperty] private IReadOnlyList<GraphPoint> positions = [];
    [ObservableProperty] private IReadOnlyList<MapNodeStyle> styles = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Details), nameof(HasNode))]
    private int selectedNode = -1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Details))]
    private int selectedEdge = -1;

    [ObservableProperty] private string groupName = string.Empty;

    public bool HasNode => SelectedNode >= 0 && SelectedNode < Map.Nodes.Count;

    /// <summary>Raised with a transaction when the user wants to see an example of a dependency.</summary>
    public event EventHandler<string>? TransactionRequested;

    public string Details
    {
        get
        {
            if (HasNode)
            {
                var n = Map.Nodes[SelectedNode];
                var calls = Map.Edges.Where(e => e.From == SelectedNode).Select(e => Map.Nodes[e.To].Name).Distinct().ToList();
                var callers = Map.Edges.Where(e => e.To == SelectedNode).Select(e => Map.Nodes[e.From].Name).Distinct().ToList();
                return $"{n.Name}: {CountedConverter.Of(n.Records, "record")}, {CountedConverter.Of(n.Errors, "error")} ({n.ErrorRate:P1})" + (n.Latency is { } l ? $", 95% of its spans within {DurationText.Humanize(l)}" : ", no durations in the logs") +
                       $". Called by {(callers.Count == 0 ? "nobody observed" : string.Join(", ", callers))}; calls {(calls.Count == 0 ? "nothing observed" : string.Join(", ", calls))}." +
                       (n.Members.Count > 1 ? $" Group of {string.Join(", ", n.Members)}." : string.Empty);
            }

            if (SelectedEdge >= 0 && SelectedEdge < Map.Edges.Count)
            {
                var e = Map.Edges[SelectedEdge];
                return $"{Map.Nodes[e.From].Name} → {Map.Nodes[e.To].Name}: {e.Calls:N0} calls, {e.Errors:N0} failed" + (e.Latency is { } l ? $", 95% within {DurationText.Humanize(l)}" : string.Empty) +
                       (e.Kind == RelationshipKind.Confirmed ? ". Confirmed by span references." : ". Inferred: the logs only show that records of one service follow those of the other.");
            }

            return "Click a service or a connection. Drag a service to place it.";
        }
    }

    /// <summary>Completes when the map shows the current settings.</summary>
    public Task Updated => _building.Completion;

    public Task ShowAsync(IReadOnlyList<Transaction> transactions, CancellationToken cancellationToken = default)
    {
        _transactions = transactions;
        return RebuildAsync(cancellationToken);
    }

    /// <summary>Services that wrote records at the replay position. Null switches the highlighting off.</summary>
    public void ShowActivity(IReadOnlyList<ServiceActivity>? activity)
    {
        var active = activity?.Where(a => a.Records > 0).Select(a => a.Service).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        if (!active.SetEquals(_active))
        {
            _active = active;
            UpdateStyles();
        }
    }

    public void SelectService(string? service)
    {
        var index = service is null ? -1 : Map.Nodes.ToList().FindIndex(n => n.Members.Contains(service, StringComparer.OrdinalIgnoreCase));
        if (index != SelectedNode)
        {
            SelectedEdge = -1;
            SelectedNode = index;
        }
    }

    private Task RebuildAsync(CancellationToken cancellationToken)
    {
        var (transactions, groups, inferred) = (_transactions, _session.Current?.View.GraphGroups ?? new Dictionary<string, string>(), ShowInferred);
        return _building.ShowAsync(() => ServiceMapBuilder.Build(transactions, groups, inferred, cancellationToken), built =>
        {
            var previous = HasNode ? Map.Nodes[SelectedNode].Name : null;
            SelectedNode = SelectedEdge = -1;
            Map = built;
            Arrange();
            UpdateStyles();
            SelectedNode = previous is null ? -1 : Map.Nodes.ToList().FindIndex(n => n.Name == previous);
        });
    }

    /// <summary>For changes by the user. A failure reaches the handler for unexpected errors.</summary>
    private async void Rebuild() => await RebuildAsync(CancellationToken.None);

    private void Arrange()
    {
        var saved = _session.Current?.View.GraphPositions ?? new Dictionary<string, GraphPosition>();
        Positions = Layout.Arrange(Map).Select((p, i) => saved.TryGetValue(Map.Nodes[i].Name, out var own) ? p with { X = own.X, Y = own.Y } : p).ToList();
    }

    private void UpdateStyles()
    {
        var path = HasNode ? Map.PathsThrough(SelectedNode) : null;
        var values = Map.Nodes.Select(n => SizeBy.Read(n)).ToList();
        var max = values.Max() ?? 0;
        Styles = Map.Nodes.Select((n, i) =>
        {
            var color = ColorBy.Read(n);
            var level = color is null ? -1 : ColorBy.Thresholds is not { } t ? -1 : color >= t.Error ? 2 : color >= t.Warning ? 1 : 0;
            var matches = Search.Length == 0 || n.Name.Contains(Search, StringComparison.OrdinalIgnoreCase) || n.Members.Any(m => m.Contains(Search, StringComparison.OrdinalIgnoreCase));
            return new MapNodeStyle(max > 0 ? Math.Sqrt((values[i] ?? 0) / max) : 0, level, n.Members.Any(_active.Contains), !matches || (path is not null && !path.Contains(i)),
                color is { } c ? ColorBy.Format(c) : "not in the logs");
        }).ToList();
    }

    partial void OnSelectedNodeChanged(int value)
    {
        GroupName = HasNode && Map.Nodes[value].Members.Count > 1 ? Map.Nodes[value].Name : string.Empty;
        UpdateStyles();
    }

    partial void OnSearchChanged(string value) => UpdateStyles();

    partial void OnIs3DChanged(bool value) => ResetView();

    partial void OnLayoutChanged(GraphLayout value) => Change(v => v with { GraphLayout = value.Id }, Arrange);

    partial void OnSizeByChanged(NodeMeasure value) => Change(v => v with { GraphNodeSize = value.Id }, UpdateStyles);

    partial void OnColorByChanged(NodeMeasure value) => Change(v => v with { GraphNodeColor = value.Id }, UpdateStyles);

    partial void OnShowInferredChanged(bool value) => Change(v => v with { ShowInferred = value }, Rebuild);

    [RelayCommand] private void ResetView() => Camera = Is3D ? Camera.Default3D : Camera.Flat;

    [RelayCommand]
    private void MoveNode(NodeMove? move)
    {
        if (move is not null)
        {
            var positions = new Dictionary<string, GraphPosition>(_session.Workspace.View.GraphPositions) { [Map.Nodes[move.Node].Name] = new(move.Position.X, move.Position.Y) };
            Change(v => v with { GraphPositions = positions }, null, Arrange);
        }
    }

    /// <summary>Forgets the positions that were set by hand.</summary>
    [RelayCommand]
    private void ArrangeAgain()
    {
        ResetView();
        Change(v => v with { GraphPositions = new Dictionary<string, GraphPosition>() }, null, Arrange);
    }

    /// <summary>Puts the selected service, or every service of the selected group, into the named group. An empty name takes them out.</summary>
    [RelayCommand]
    private void Group()
    {
        if (!HasNode)
        {
            return;
        }

        var groups = new Dictionary<string, string>(_session.Workspace.View.GraphGroups);
        foreach (var member in Map.Nodes[SelectedNode].Members)
        {
            groups.Remove(member);
            if (GroupName.Trim().Length > 0)
            {
                groups[member] = GroupName.Trim();
            }
        }

        Change(v => v with { GraphGroups = groups }, null, Rebuild);
    }

    [RelayCommand]
    private void ShowExample()
    {
        var edge = SelectedEdge >= 0 ? Map.Edges[SelectedEdge] : HasNode ? Map.Edges.Where(e => e.From == SelectedNode || e.To == SelectedNode).MaxBy(e => e.Errors) : null;
        if (edge?.Transactions.FirstOrDefault() is { } id)
        {
            TransactionRequested?.Invoke(this, id);
        }
    }

    private void LoadPreferences()
    {
        if (_session.Current?.View is not { } view)
        {
            return;
        }

        _loading = true;
        Layout = GraphLayout.Find(view.GraphLayout);
        SizeBy = NodeMeasure.Find(view.GraphNodeSize, "records");
        ColorBy = NodeMeasure.Find(view.GraphNodeColor, "error-rate");
        ShowInferred = view.ShowInferred;
        _loading = false;
        _transactions = [];
        Rebuild();
    }

    /// <param name="before">Applied at once.</param>
    /// <param name="after">Applied when the workspace has the new value.</param>
    private async void Change(Func<ViewPreferences, ViewPreferences> change, Action? before, Action? after = null)
    {
        if (_loading)
        {
            return;
        }

        before?.Invoke();
        await _session.UpdateAsync(w => w with { View = change(w.View) });
        after?.Invoke();
    }
}
