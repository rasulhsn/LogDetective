using System.Diagnostics;
using LogDetective.Application.Remote;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Sftp;

namespace LogDetective.Infrastructure.Tests.Remote;

/// <summary>
/// Measures how much of a remote file is transferred, with a server on the same computer. A measurement, not a check of a
/// function, so it runs only when LOGDETECTIVE_BENCHMARK names the file for the result.
/// </summary>
public sealed class TransferMeasurement
{
    private const int Lines = 2_000_000;
    private const double Megabyte = 1024 * 1024;

    private static readonly string? Output = Environment.GetEnvironmentVariable("LOGDETECTIVE_BENCHMARK");

    private sealed class BenchmarkFactAttribute : FactAttribute
    {
        public BenchmarkFactAttribute() => Skip = string.IsNullOrEmpty(Output) ? "LOGDETECTIVE_BENCHMARK is not set." : null;
    }

    [BenchmarkFact]
    public async Task Reading_a_remote_file()
    {
        await using var host = new RemoteHost();
        var file = host.Server.Files.Write("/logs/app.log", RemoteHost.Lines(0, Lines));
        var size = file.Length;
        var full = await host.SourceAsync("/logs/app.log", (SftpSourceSettings.ReadMode, "full"));
        var cached = await host.SourceAsync("/logs/app.log", (SftpSourceSettings.ReadMode, "full"), (SftpSourceSettings.UseCache, "true"));
        var end = await host.SourceAsync("/logs/app.log", (SftpSourceSettings.LastLines, "10000"));
        var rows = new List<string>
        {
            FormattableString.Invariant($"File of {size / Megabyte:N0} MB, {Lines:N0} records."), "",
            "| Reading | Records | Time | Transferred | Rate |", "|---|---:|---:|---:|---:|",
        };
        await MeasureAsync("Complete file", full);
        await MeasureAsync("The last 10,000 lines", end);
        await MeasureAsync("Complete file with local copies, first time", cached);
        await MeasureAsync("Complete file with local copies, again", cached);
        file.Append(System.Text.Encoding.UTF8.GetBytes(RemoteHost.Lines(Lines, 10_000)));
        await MeasureAsync("The same after 10,000 new lines", cached);
        await File.WriteAllLinesAsync(Output!, rows);

        async Task MeasureAsync(string name, LogSourceConfiguration configuration)
        {
            var before = Interlocked.Read(ref host.Server.BytesSent);
            var watch = Stopwatch.StartNew();
            var records = 0;
            await foreach (var _ in host.Connector.QueryAsync("remote", configuration, new Domain.Queries.LogQuery { MaxResults = int.MaxValue }, _ => { }, CancellationToken.None))
            {
                records++;
            }

            var (time, bytes) = (watch.Elapsed.TotalSeconds, Interlocked.Read(ref host.Server.BytesSent) - before);
            rows.Add(FormattableString.Invariant($"| {name} | {records:N0} | {time:N1} s | {bytes / Megabyte:N1} MB | {bytes / Megabyte / time:N1} MB/s |"));
        }
    }
}
