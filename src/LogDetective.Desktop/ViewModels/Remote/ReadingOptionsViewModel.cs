using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Common;
using LogDetective.Application.Remote;
using LogDetective.Application.Sources;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Sources;

namespace LogDetective.Desktop.ViewModels.Remote;

/// <summary>How much of the chosen files is read, and what that will transfer (step 5).</summary>
public sealed partial class ReadingOptionsViewModel(RemoteSessionPool sessions) : ObservableObject
{
    private readonly Debounce _debounce = new(TimeSpan.FromMilliseconds(400));
    private readonly LatestRequest _estimating = new();
    private string? _profileId;
    private IReadOnlyList<ChosenPath> _chosen = [];
    private RemoteFileSelection? _files;

    [ObservableProperty] private string? sourceName;
    [ObservableProperty] private bool includeRotated;
    [ObservableProperty] private bool hasDirectories;
    [ObservableProperty] private int depth;
    [ObservableProperty] private int maxFiles = 200;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLastLines), nameof(IsLastBytes), nameof(IsFull))]
    private RemoteReadMode mode;

    [ObservableProperty] private int lastLines = RemoteReadOptions.DefaultLastLines;
    [ObservableProperty] private int lastMegabytes = 10;
    [ObservableProperty] private bool useCache;
    [ObservableProperty] private int bandwidthKilobytes;
    [ObservableProperty] private int chunkKilobytes = 256;
    [ObservableProperty] private int pollMilliseconds = 1_000;
    [ObservableProperty] private int idlePollMilliseconds = 15_000;

    [ObservableProperty] private bool isEstimating;
    [ObservableProperty] private string? estimate;

    /// <summary>Compressed files that have to be transferred completely.</summary>
    [ObservableProperty] private string? transferNotice;

    /// <summary>What could not be looked at.</summary>
    [ObservableProperty] private IReadOnlyList<string> problems = [];

    public bool IsLastLines { get => Mode == RemoteReadMode.LastLines; set => Choose(value, RemoteReadMode.LastLines); }

    public bool IsLastBytes { get => Mode == RemoteReadMode.LastBytes; set => Choose(value, RemoteReadMode.LastBytes); }

    public bool IsFull { get => Mode == RemoteReadMode.Full; set => Choose(value, RemoteReadMode.Full); }

    /// <summary>Takes the settings of an existing source, or the usual ones.</summary>
    public void Load(LogSourceConfiguration configuration, string? name)
    {
        var options = RemoteReadOptions.From(configuration);
        SourceName = name;
        IncludeRotated = configuration.GetBool(FileSourceSettings.IncludeRotated);
        (Depth, MaxFiles, Mode, LastLines) = (options.Limits.MaxDepth, options.Limits.MaxFiles, options.Mode, options.LastLines);
        (LastMegabytes, UseCache) = ((int)(options.LastBytes / 1024 / 1024), options.UseCache);
        (BandwidthKilobytes, ChunkKilobytes) = ((int)(options.BytesPerSecond / 1024), options.ChunkBytes / 1024);
        (PollMilliseconds, IdlePollMilliseconds) = ((int)options.Poll.TotalMilliseconds, (int)options.IdlePoll.TotalMilliseconds);
    }

    /// <summary>Looks up the chosen files on the server to say what reading them will transfer.</summary>
    public Task ShowAsync(string profileId, IReadOnlyList<ChosenPath> chosen)
    {
        (_profileId, _chosen, HasDirectories) = (profileId, chosen, chosen.Any(c => c.IsDirectory));
        return FindFilesAsync();
    }

    public void Stop() => _estimating.Cancel();

    public LogSourceConfiguration Apply(LogSourceConfiguration configuration) => configuration
        .With(SftpSourceSettings.Paths, FileSourceSettings.JoinPaths(_chosen.Select(c => c.Path)))
        .With(FileSourceSettings.IncludeRotated, IncludeRotated ? "true" : "false")
        .With(SftpSourceSettings.Depth, Depth.ToString())
        .With(SftpSourceSettings.MaxFiles, MaxFiles.ToString())
        .With(SftpSourceSettings.ReadMode, Mode switch { RemoteReadMode.Full => "full", RemoteReadMode.LastBytes => "bytes", _ => "lines" })
        .With(SftpSourceSettings.LastLines, LastLines.ToString())
        .With(SftpSourceSettings.LastMegabytes, LastMegabytes.ToString())
        .With(SftpSourceSettings.UseCache, UseCache ? "true" : "false")
        .With(SftpSourceSettings.BandwidthKilobytes, BandwidthKilobytes.ToString())
        .With(SftpSourceSettings.ChunkKilobytes, ChunkKilobytes.ToString())
        .With(SftpSourceSettings.PollMilliseconds, PollMilliseconds.ToString())
        .With(SftpSourceSettings.IdlePollMilliseconds, IdlePollMilliseconds.ToString());

    /// <summary>Asks the server again, for example after a file was added there.</summary>
    [RelayCommand]
    private async Task FindFilesAsync()
    {
        if (_profileId is not { } profileId || _chosen.Count == 0)
        {
            return;
        }

        var cancellationToken = _estimating.Next();
        (IsEstimating, _files, Estimate, TransferNotice, Problems) = (true, null, "Looking at the chosen files…", null, []);
        var (paths, rotated, limits) = (_chosen.Select(c => c.Path).ToList(), IncludeRotated, Options().Limits);
        try
        {
            var found = await Task.Run(async () =>
            {
                await using var lease = await sessions.AcquireAsync(profileId, cancellationToken);
                return await RemoteFileFinder.FindAsync(lease.Files, paths, rotated, limits, cancellationToken);
            }, cancellationToken);
            if (!cancellationToken.IsCancellationRequested)
            {
                (_files, IsEstimating) = (found, false);
                ShowEstimate();
            }
        }
        catch (OperationCanceledException)
        {
            // Asked again with other settings, or the window was closed.
        }
        catch (RemoteException ex)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                (IsEstimating, Estimate, Problems) = (false, "The size is not known.", [ex.Message]);
            }
        }
    }

    private void ShowEstimate()
    {
        if (_files is not { } files)
        {
            return;
        }

        Problems = files.Problems;
        if (files.Files.Count == 0)
        {
            (Estimate, TransferNotice) = ("There is no log file to read here.", null);
            return;
        }

        var result = RemoteTransferEstimate.For(files.Files, Options());
        Estimate = $"{CountedFiles(files.Files.Count)}, {ByteText.Format(result.Selected)} on the server. " +
                   (result.IsPartial ? $"A search transfers about {ByteText.Format(result.Bytes)} and sees only the end of the files."
                       : $"A search transfers up to {ByteText.Format(result.Bytes)} and sees the complete files.");
        TransferNotice = result.CompleteTransfers.Count == 0 ? null
            : $"{CountedFiles(result.CompleteTransfers.Count)} compressed: {ByteText.Format(result.CompleteTransferBytes)} must be transferred completely, even to show only the end.";
    }

    private static string CountedFiles(int files) => files == 1 ? "1 file" : $"{files:N0} files";

    private RemoteReadOptions Options() => RemoteReadOptions.From(Apply(new LogSourceConfiguration()));

    private void Choose(bool chosen, RemoteReadMode value)
    {
        if (chosen)
        {
            Mode = value;
        }
    }

    partial void OnModeChanged(RemoteReadMode value) => ShowEstimate();

    partial void OnLastLinesChanged(int value) => ShowEstimate();

    partial void OnLastMegabytesChanged(int value) => ShowEstimate();

    partial void OnIncludeRotatedChanged(bool value) => _debounce.Run(() => _ = FindFilesAsync());

    partial void OnDepthChanged(int value) => _debounce.Run(() => _ = FindFilesAsync());

    partial void OnMaxFilesChanged(int value) => _debounce.Run(() => _ = FindFilesAsync());
}
