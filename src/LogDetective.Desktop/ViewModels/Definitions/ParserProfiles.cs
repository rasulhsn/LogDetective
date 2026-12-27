using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Parsing;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels.Builder;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Parsing;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Desktop.ViewModels.Definitions;

public sealed class ParserProfilesViewModel(WorkspaceSession session, IDialogService dialogs, IParserProfileService service)
    : DefinitionListViewModel<ParserProfile, ParserProfileItem>(session, dialogs)
{
    private const int SampleChars = 64 * 1024;

    public override string Title => "Parser formats";

    public override string Help => "Describe a log format once and select it as the parser of any file source. Nothing has to be programmed.";

    protected override string Kind => "parser-formats";

    protected override IReadOnlyList<ParserProfile> Read(Workspace workspace) => workspace.ParserProfiles;

    protected override Workspace Write(Workspace workspace, IReadOnlyList<ParserProfile> items) => workspace with { ParserProfiles = items };

    protected override string IdOf(ParserProfile item) => item.Id;

    protected override ParserProfile CreateNew(string id) => new()
    {
        Id = id, Name = "New format", Pattern = @"^(?<timestamp>\S+ \S+) \[(?<level>\w+)\] (?<service>\S+) (?<message>.*)$",
    };

    protected override ParserProfile Copy(ParserProfile item, string id, string? name = null) => item with { Id = id, Name = name ?? item.Name };

    protected override ParserProfileItem Edit(ParserProfile item) => new(item, service, ReadSample);

    protected override IReadOnlyList<string> Validate(ParserProfile item) => service.Validate(item);

    private string? ReadSample()
    {
        if (Dialogs.OpenFile("Sample log file", "All files|*.*") is not { } path)
        {
            return null;
        }

        try
        {
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            var buffer = new char[SampleChars];
            var length = reader.ReadBlock(buffer);
            return new string(buffer, 0, length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.ShowError("Sample log file", ex.Message);
            return null;
        }
    }
}

public sealed partial class FieldMappingViewModel : EditNode
{
    public static IReadOnlyList<string> Targets { get; } =
        ["timestamp", "level", "message", "service", "host", "environment", "trace_id", "span_id", "correlation_id", "exception_type", "exception_message", "stack_trace"];

    [ObservableProperty] private string source = string.Empty;
    [ObservableProperty] private string target = string.Empty;
}

public sealed partial class ParserProfileItem : DefinitionItem<ParserProfile>
{
    private readonly IParserProfileService _service;
    private readonly Func<string?> _readSample;
    private readonly Debounce _preview = new(TimeSpan.FromMilliseconds(300));

    public ParserProfileItem(ParserProfile profile, IParserProfileService service, Func<string?> readSample) : base(profile.Id, profile.Name, profile.Description, true)
    {
        _service = service;
        _readSample = readSample;
        Fields = new EditList<FieldMappingViewModel>(this);
        Fields.Reset(profile.Fields.Select(f => new FieldMappingViewModel { Source = f.Source, Target = f.Target }));
        kind = profile.Kind;
        pattern = profile.Pattern ?? string.Empty;
        recordStart = profile.RecordStartPattern ?? string.Empty;
        recordElement = profile.RecordElement ?? string.Empty;
        timestampFormats = string.Join(Environment.NewLine, profile.TimestampFormats);
        levels = string.Join(Environment.NewLine, profile.LevelMap.Select(p => $"{p.Key} = {p.Value}"));
        Changed += (_, _) => _preview.Run(ShowPreview);
    }

    public static IReadOnlyList<ParserProfileKind> Kinds { get; } = Enum.GetValues<ParserProfileKind>();

    public override string Summary => Kind.ToString();

    public override bool CanBeDisabled => false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary), nameof(IsRegex), nameof(IsXml), nameof(SourceHelp))]
    private ParserProfileKind kind;

    [ObservableProperty] private string pattern;
    [ObservableProperty] private string recordStart;
    [ObservableProperty] private string recordElement;
    [ObservableProperty] private string timestampFormats;
    [ObservableProperty] private string levels;

    public EditList<FieldMappingViewModel> Fields { get; }

    public bool IsRegex => Kind == ParserProfileKind.Regex;

    public bool IsXml => Kind == ParserProfileKind.Xml;

    public string SourceHelp => Kind switch
    {
        ParserProfileKind.Regex => "Name of a group in the pattern",
        ParserProfileKind.Json => "JSON path, such as log.origin.name or items[0].id",
        _ => "XML path, such as System/Level or @level",
    };

    // ---- Preview: not part of the definition -------------------------------------------------------------------

    [ObservableProperty] private string sample = string.Empty;
    [ObservableProperty] private string previewStatus = "Paste sample lines to see how they are read.";

    public ObservableCollection<LogEntry> PreviewRecords { get; } = [];

    protected override bool IsEdit(string? propertyName) =>
        base.IsEdit(propertyName) && propertyName is not (nameof(Sample) or nameof(PreviewStatus) or nameof(IsRegex) or nameof(IsXml) or nameof(SourceHelp));

    partial void OnSampleChanged(string value) => _preview.Run(ShowPreview);

    [RelayCommand] private void AddField() => Fields.Add(new FieldMappingViewModel());

    [RelayCommand]
    private void LoadSample()
    {
        if (_readSample() is { } text)
        {
            Sample = text;
        }
    }

    public void ShowPreview()
    {
        PreviewRecords.Clear();
        if (Sample.Length == 0)
        {
            PreviewStatus = "Paste sample lines to see how they are read.";
            return;
        }

        try
        {
            var preview = _service.Preview(ToDefinition(), Sample);
            foreach (var record in preview.Records)
            {
                PreviewRecords.Add(record);
            }

            PreviewStatus = preview.Errors.Count > 0
                ? string.Join(" ", preview.Errors)
                : $"{preview.Records.Count} record(s), {preview.Malformed} not understood, {preview.WithoutTimestamp} without a timestamp.";
        }
        catch (FormatException ex)
        {
            PreviewStatus = ex.Message;
        }
    }

    public override ParserProfile ToDefinition() => new()
    {
        Id = Id,
        Name = Name.Trim(),
        Description = DescriptionOrNull,
        Kind = Kind,
        Pattern = IsRegex ? Pattern : null,
        RecordStartPattern = IsRegex && RecordStart.Length > 0 ? RecordStart : null,
        RecordElement = IsXml ? RecordElement.Trim() : null,
        Fields = Fields.Select(f => new ParserFieldMapping(f.Source.Trim(), f.Target.Trim())).ToList(),
        TimestampFormats = Lines(TimestampFormats).ToList(),
        LevelMap = Lines(Levels).Select(ParseLevel).GroupBy(p => p.Text, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last().Level),
    };

    private static (string Text, string Level) ParseLevel(string line) =>
        line.Split('=', 2, StringSplitOptions.TrimEntries) is [{ Length: > 0 } text, { Length: > 0 } level]
            ? (text, level)
            : throw new FormatException($"'{line}' is not a level mapping. Write lines such as E = Error.");

    private static string[] Lines(string text) => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
