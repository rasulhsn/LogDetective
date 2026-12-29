using CommunityToolkit.Mvvm.ComponentModel;
using LogDetective.Application.Common;
using LogDetective.Application.Remote;

namespace LogDetective.Desktop.ViewModels.Remote;

/// <summary>What one remote source is doing: connection, file, transfer and problems. Refreshed while something happens.</summary>
public sealed partial class RemoteActivityViewModel(RemoteActivityMonitor monitor) : ObservableObject
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private string? _sourceId;
    private int _version;

    [ObservableProperty] private RemoteState state;
    [ObservableProperty] private string stateText = string.Empty;
    [ObservableProperty] private bool hasActivity;
    [ObservableProperty] private IReadOnlyList<FieldRow> rows = [];
    [ObservableProperty] private IReadOnlyList<string> warnings = [];

    /// <summary>Null shows nothing.</summary>
    public void Show(string? sourceId)
    {
        _sourceId = sourceId;
        _ = FollowAsync(++_version);
    }

    private async Task FollowAsync(int version)
    {
        while (version == _version && Refresh())
        {
            await Task.Delay(Interval);
        }
    }

    /// <summary>False when nothing is going on, so nobody has to look again.</summary>
    private bool Refresh()
    {
        if (_sourceId is not { } id || monitor.Find(id)?.Snapshot() is not { Connection: not null } now)
        {
            (HasActivity, Rows, Warnings) = (false, [], []);
            return false;
        }

        (HasActivity, State, StateText, Rows, Warnings) = (true, now.State, RemoteActivityText.State(now), RemoteActivityText.Rows(now), now.Warnings);
        return now.State is not (RemoteState.Disconnected or RemoteState.Failed);
    }
}

/// <summary>Puts the activity of a remote source into words.</summary>
public static class RemoteActivityText
{
    public static string State(RemoteActivitySnapshot now) => now.State switch
    {
        RemoteState.Connecting => "Connecting…",
        RemoteState.Reconnecting => $"Reconnecting (attempt {now.ReconnectAttempt})",
        _ => now.State.ToString(),
    };

    /// <summary>One line for the list of sources below the results.</summary>
    public static string Transfer(RemoteActivitySnapshot now) => Amount(now) + (now.BytesPerSecond > 0 ? $" · {ByteText.Format(now.BytesPerSecond)}/s" : string.Empty);

    /// <summary>The expected amount is an estimate and helps only until it is reached.</summary>
    private static string Amount(RemoteActivitySnapshot now) =>
        ByteText.Format(now.Bytes) + (now.State == RemoteState.Reading && now.TotalBytes is { } total && total > now.Bytes ? $" of about {ByteText.Format(total)}" : string.Empty);

    public static IReadOnlyList<FieldRow> Rows(RemoteActivitySnapshot now)
    {
        var rows = new List<FieldRow>
        {
            Row("Connection", now.Connection),
            Row("Remote file", now.Path is null ? null : now.Path + (now.ActiveFiles > 1 ? $" and {now.ActiveFiles - 1:N0} more" : string.Empty)),
            Row("Transferred", Amount(now)),
            Row("Transfer rate", $"{ByteText.Format(now.BytesPerSecond)}/s"),
            Row("Last data received", Time(now.LastRead)),
            Row("Last answer of the server", Time(now.LastRefresh)),
        };
        if (now.State == RemoteState.Reconnecting)
        {
            rows.Add(Row("Next attempt", Time(now.NextAttempt)));
        }

        if (now.Error is not null)
        {
            rows.Add(Row("Problem", now.Error));
        }

        return rows;
    }

    private static FieldRow Row(string name, string? value) => new(name, value ?? "—", string.Empty);

    private static string? Time(DateTimeOffset? time) => time?.ToLocalTime().ToString("HH:mm:ss");
}

/// <summary>Writes what remote sources do into the rows that show the progress of a search or of a live view.</summary>
public sealed class RemoteStatusRows(RemoteActivityMonitor monitor)
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    public async Task FollowAsync(IReadOnlyCollection<SourceRunStatus> rows, Func<bool> isActive)
    {
        while (isActive())
        {
            Update(rows);
            await Task.Delay(Interval);
        }

        Update(rows);
    }

    private void Update(IReadOnlyCollection<SourceRunStatus> rows)
    {
        foreach (var row in rows)
        {
            if (monitor.Find(row.SourceId)?.Snapshot() is not { Connection: not null } now)
            {
                continue;
            }

            row.Transfer = RemoteActivityText.Transfer(now);
            if (!row.IsFinished && now.State != RemoteState.Disconnected)
            {
                row.State = RemoteActivityText.State(now);
            }
        }
    }

    public void SetPaused(IEnumerable<SourceRunStatus> rows, bool paused)
    {
        foreach (var row in rows)
        {
            monitor.Find(row.SourceId)?.SetPaused(paused);
        }
    }
}
