using LogDetective.Application.Detection;
using LogDetective.Application.Quality.Records;

namespace LogDetective.Application.Quality.Collectors;

/// <summary>Finds the message patterns. The analysis runs it first, so other collectors can use the pattern of a record.</summary>
public sealed class TemplateCollector : IRecordCollector
{
    private const int MaxNamed = 10_000;
    private const int MaxServices = 50;
    private const int MaxEventIds = 5;

    private readonly TemplateMiner _miner = new();
    private readonly Dictionary<string, MessageTemplate> _named = new(StringComparer.Ordinal);
    private readonly Dictionary<LogTemplate, MessageTemplate> _mined = [];

    public IEnumerable<MessageTemplate> Templates => _named.Values.Concat(_mined.Values);

    public int Count => _named.Count + _mined.Count;

    /// <summary>Messages without a pattern, because too many patterns were found.</summary>
    public long Unassigned { get; private set; }

    public void Observe(QualityRecord record)
    {
        if (record.IsUnreadable)
        {
            return;
        }

        if (Find(record) is not { } template)
        {
            Unassigned++;
            return;
        }

        record.Template = template;
        template.Count++;
        template.Bytes += record.Size;
        template.Levels[(int)record.Level]++;
        if (template.Services.TryGetValue(record.Service, out var known) || template.Services.Count < MaxServices)
        {
            template.Services[record.Service] = known + 1;
        }

        if (record[FieldRole.EventId] is { } eventId && template.EventIds.Count < MaxEventIds)
        {
            template.EventIds.Add(eventId);
        }

        template.WithFields += record.Fields.Any(f => f.Node.Role == FieldRole.None && !f.IsEmpty) ? 1 : 0;
        if (record.Entry.Timestamp is { } time)
        {
            var minute = time.UtcTicks / TimeSpan.TicksPerMinute;
            template.InMinute = minute == template.Minute ? template.InMinute + 1 : 1;
            template.Minute = minute;
            template.BusiestMinute = Math.Max(template.BusiestMinute, template.InMinute);
            template.Minutes.Add((ulong)minute);
        }
    }

    private MessageTemplate? Find(QualityRecord record)
    {
        if (record[FieldRole.Template] is { } name)
        {
            if (!_named.TryGetValue(name, out var named) && _named.Count < MaxNamed)
            {
                _named[name] = named = new MessageTemplate(name, record.Entry);
            }

            return named;
        }

        if (_miner.Add(record.Entry) is not { } mined)
        {
            return null;
        }

        if (!_mined.TryGetValue(mined, out var template))
        {
            _mined[mined] = template = new MessageTemplate(mined);
        }

        return template;
    }
}
