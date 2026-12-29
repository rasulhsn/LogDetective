using LogDetective.Application.Quality.Records;
using LogDetective.Application.Quality.Statistics;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Quality.Collectors;

/// <summary>What was observed of one field.</summary>
public sealed class ObservedField(FieldNode node)
{
    public FieldNode Node => node;

    /// <summary>Records that contain the field, empty or not.</summary>
    public long Present { get; internal set; }

    public long Nulls { get; internal set; }

    /// <summary>Empty texts, lists and objects.</summary>
    public long Empty { get; internal set; }

    /// <summary>Records by <see cref="FieldKind"/>. Null is not a type.</summary>
    internal long[] Kinds { get; } = new long[Enum.GetValues<FieldKind>().Length];

    internal DistinctCounter Distinct { get; } = new();

    internal Dictionary<string, FieldInOneService> Services { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Records in which an object had each of its forms. Limited; the rest is in <see cref="OtherForms"/>.</summary>
    internal Dictionary<ulong, long> Forms { get; } = [];

    internal long OtherForms { get; set; }

    internal List<LogEntry> Examples { get; } = [];

    internal Dictionary<FieldKind, LogEntry> ExampleOfKind { get; } = [];

    public DateTimeOffset? First { get; internal set; }

    public DateTimeOffset? Last { get; internal set; }

    internal long LastRecord { get; set; } = -1;
}

/// <summary>One field in the records of one service.</summary>
internal sealed class FieldInOneService(int kinds)
{
    public long Present { get; set; }

    public long[] Kinds { get; } = new long[kinds];
}

/// <summary>A count that is reached without another search once it is known.</summary>
internal sealed class Counter
{
    public long Value { get; set; }
}

/// <summary>The records of one instance of a service.</summary>
internal sealed class ObservedInstance
{
    public long Records { get; set; }

    public Dictionary<FieldNode, Counter> Fields { get; } = [];

    internal NodeTable<Counter> Known { get; } = new();
}

/// <summary>Values by <see cref="FieldNode.Id"/>. The collector asks for each field of each record, and a table answers faster than a dictionary.</summary>
internal sealed class NodeTable<T>
    where T : class
{
    private T?[] _items = new T?[64];

    public T? this[FieldNode node]
    {
        get => node.Id < _items.Length ? _items[node.Id] : null;
        set
        {
            if (node.Id >= _items.Length)
            {
                Array.Resize(ref _items, Math.Max(node.Id + 1, _items.Length * 2));
            }

            _items[node.Id] = value;
        }
    }
}

/// <summary>What was observed of one service, for a comparison of its records with each other.</summary>
internal sealed class ObservedSchema
{
    public long Records { get; set; }

    public long Structured { get; set; }

    /// <summary>Records along the time of the service.</summary>
    public ProgressiveCounts Along { get; } = new();

    public Dictionary<FieldNode, ProgressiveCounts> Fields { get; } = [];

    /// <summary>Records and fields by instance of the service.</summary>
    public Dictionary<string, ObservedInstance> Instances { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal NodeTable<ProgressiveCounts> Known { get; } = new();
}

/// <summary>Discovers the fields of the logs and how they are used.</summary>
public sealed class FieldCollector : IRecordCollector
{
    public const int MaxFields = 2_000;
    private const int MaxServices = 100;
    private const int MaxInstances = 20;
    private const int MaxForms = 32;
    private const int MaxExamples = 5;
    private const int MaxFieldsPerService = 400;

    private readonly Dictionary<FieldNode, ObservedField> _fields = [];
    private readonly NodeTable<ObservedField> _known = new();
    private readonly Dictionary<string, NodeTable<FieldInOneService>> _services = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<ObservedField> Fields => _fields.Values;

    internal Dictionary<string, ObservedSchema> Schemas { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Records with fields.</summary>
    public long Records { get; private set; }

    /// <summary>Fields that were left out because there are too many different names.</summary>
    public long Dropped { get; private set; }

    public void Observe(QualityRecord record)
    {
        if (record.IsUnreadable || record.Fields.Count == 0)
        {
            return;
        }

        Records++;
        ObservedSchema? schema = null;
        ObservedInstance? instance = null;
        if (record.Shape == RecordShape.Structured && (Schemas.TryGetValue(record.Service, out schema) || Schemas.Count < MaxServices))
        {
            schema ??= Schemas[record.Service] = new ObservedSchema();
            schema.Along.Add(schema.Structured);
            if (record.Entry.HostName is { } host && (schema.Instances.TryGetValue(host, out instance) || schema.Instances.Count < MaxInstances))
            {
                instance ??= schema.Instances[host] = new ObservedInstance();
                instance.Records++;
            }
        }

        if (!_services.TryGetValue(record.Service, out var service) && _services.Count < MaxServices)
        {
            _services[record.Service] = service = new NodeTable<FieldInOneService>();
        }

        foreach (var value in record.Fields)
        {
            if (_known[value.Node] is not { } field)
            {
                if (_fields.Count >= MaxFields)
                {
                    Dropped++;
                    continue;
                }

                _known[value.Node] = _fields[value.Node] = field = new ObservedField(value.Node);
            }

            Add(field, value, record, service);
            if (schema is not null && value.Kind != FieldKind.Null)
            {
                if (schema.Known[value.Node] is null && schema.Fields.Count < MaxFieldsPerService)
                {
                    schema.Known[value.Node] = schema.Fields[value.Node] = new ProgressiveCounts();
                }

                schema.Known[value.Node]?.Add(schema.Structured);
                if (instance is not null)
                {
                    if (instance.Known[value.Node] is null && instance.Fields.Count < MaxFieldsPerService)
                    {
                        instance.Known[value.Node] = instance.Fields[value.Node] = new Counter();
                    }

                    if (instance.Known[value.Node] is { } counter)
                    {
                        counter.Value++;
                    }
                }
            }
        }

        if (schema is not null)
        {
            schema.Structured++;
        }
    }

    private static void Add(ObservedField field, FieldValue value, QualityRecord record, NodeTable<FieldInOneService>? service)
    {
        if (field.LastRecord != record.Index)
        {
            field.LastRecord = record.Index;
            field.Present++;
            if (record.Entry.Timestamp is { } time)
            {
                field.First = field.First is null || time < field.First ? time : field.First;
                field.Last = field.Last is null || time > field.Last ? time : field.Last;
            }
        }

        if (service is not null)
        {
            var known = service[field.Node] ??= field.Services[record.Service] = new FieldInOneService(field.Kinds.Length);
            known.Present++;
            known.Kinds[(int)value.Kind]++;
        }

        field.Kinds[(int)value.Kind]++;
        if (value.Kind == FieldKind.Null)
        {
            field.Nulls++;
            return;
        }

        if (value.IsEmpty)
        {
            field.Empty++;
        }

        if (value.Kind == FieldKind.Object)
        {
            if (field.Forms.TryGetValue(value.Hash, out var forms) || field.Forms.Count < MaxForms)
            {
                field.Forms[value.Hash] = forms + 1;
            }
            else
            {
                field.OtherForms++;
            }

            return;
        }

        if (field.Kinds[(int)value.Kind] == 1)
        {
            field.ExampleOfKind[value.Kind] = record.Entry;
        }

        if (field.Distinct.Add(value.Hash) && field.Examples.Count < MaxExamples && !value.IsEmpty)
        {
            field.Examples.Add(record.Entry);
        }
    }
}
