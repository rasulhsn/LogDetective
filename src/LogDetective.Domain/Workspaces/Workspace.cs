using LogDetective.Domain.Detection;
using LogDetective.Domain.Fields;
using LogDetective.Domain.Parsing;
using LogDetective.Domain.Quality;
using LogDetective.Domain.Relationships;
using LogDetective.Domain.Sequences;
using LogDetective.Domain.Sources;

namespace LogDetective.Domain.Workspaces;

/// <summary>An investigation context: sources, saved queries, notes and bookmarks (FR-001, FR-002).</summary>
public sealed record Workspace
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public string? Description { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    public DateTimeOffset? LastOpenedAt { get; init; }

    public IReadOnlyList<LogSource> Sources { get; init; } = [];

    public IReadOnlyList<SavedQuery> SavedQueries { get; init; } = [];

    public IReadOnlyList<Bookmark> Bookmarks { get; init; } = [];

    public IReadOnlyList<InvestigationNote> Notes { get; init; } = [];

    /// <summary>Fingerprints of error groups the user chose to ignore. Records are never deleted (FR-078).</summary>
    public IReadOnlyList<string> IgnoredErrorFingerprints { get; init; } = [];

    public IReadOnlyList<ParserProfile> ParserProfiles { get; init; } = [];

    public IReadOnlyList<VirtualField> VirtualFields { get; init; } = [];

    public IReadOnlyList<CorrelationRule> CorrelationRules { get; init; } = CorrelationRule.Standard;

    public RelationshipSettings Relationships { get; init; } = new();

    public ClockSettings Clocks { get; init; } = new();

    public IReadOnlyList<SequencePattern> SequencePatterns { get; init; } = [];

    public IReadOnlyList<DetectionRule> DetectionRules { get; init; } = [];

    public IReadOnlyList<DetectorSettings> Detectors { get; init; } = [];

    public QualitySettings Quality { get; init; } = new();

    public ViewPreferences View { get; init; } = new();

    public static Workspace Create(string name, DateTimeOffset now, string? description = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new Workspace
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name.Trim(),
            Description = description,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    public LogSource? FindSource(string sourceId) => Sources.FirstOrDefault(s => s.Id == sourceId);

    public Workspace WithSource(LogSource source, DateTimeOffset now)
    {
        var sources = Sources.Where(s => s.Id != source.Id).ToList();
        var index = Sources.ToList().FindIndex(s => s.Id == source.Id);
        if (index < 0)
        {
            sources.Add(source);
        }
        else
        {
            sources.Insert(index, source);
        }

        return this with { Sources = sources, UpdatedAt = now };
    }

    public Workspace WithoutSource(string sourceId, DateTimeOffset now) =>
        this with { Sources = Sources.Where(s => s.Id != sourceId).ToList(), UpdatedAt = now };

    public Workspace WithSavedQuery(SavedQuery query, DateTimeOffset now) =>
        this with
        {
            SavedQueries = SavedQueries.Where(q => q.Id != query.Id).Append(query).ToList(),
            UpdatedAt = now,
        };

    public Workspace WithoutSavedQuery(string queryId, DateTimeOffset now) =>
        this with { SavedQueries = SavedQueries.Where(q => q.Id != queryId).ToList(), UpdatedAt = now };

    public Workspace WithBookmark(Bookmark bookmark, DateTimeOffset now) =>
        this with
        {
            Bookmarks = Bookmarks.Where(b => b.Id != bookmark.Id).Append(bookmark).ToList(),
            UpdatedAt = now,
        };

    public Workspace WithoutBookmark(string bookmarkId, DateTimeOffset now) =>
        this with { Bookmarks = Bookmarks.Where(b => b.Id != bookmarkId).ToList(), UpdatedAt = now };

    public Workspace WithNote(InvestigationNote note, DateTimeOffset now) =>
        this with
        {
            Notes = Notes.Where(n => n.Id != note.Id).Append(note).ToList(),
            UpdatedAt = now,
        };

    public Workspace WithoutNote(string noteId, DateTimeOffset now) =>
        this with { Notes = Notes.Where(n => n.Id != noteId).ToList(), UpdatedAt = now };
}
