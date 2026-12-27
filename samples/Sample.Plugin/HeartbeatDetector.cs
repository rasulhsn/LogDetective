using System.Globalization;
using LogDetective.Application.Detection;
using LogDetective.Domain.Detection;

namespace Sample.Plugin;

/// <summary>Reports pauses in messages that a service should write regularly.</summary>
public sealed class HeartbeatDetector : IDetector
{
    public string Id => SamplePlugin.Id + ".heartbeat";

    public string Name => "Missing heartbeat";

    public string Description => "A regular message of a service did not appear for longer than allowed.";

    public IReadOnlyList<DetectorSetting> Settings { get; } =
    [
        new("match", "Heartbeat messages", DetectorSettingKind.Expression, "message CONTAINS 'heartbeat'", "LDQL condition that selects the regular messages."),
        new("pause", "Longest allowed pause", DetectorSettingKind.Duration, "1m", "A longer pause is reported."),
    ];

    public IEnumerable<Finding> Detect(DetectionInput input, DetectorValues values, CancellationToken cancellationToken)
    {
        var isHeartbeat = input.Compile(values.Text("match"));
        var allowed = values.Duration("pause");
        foreach (var service in input.Dated.Where(e => isHeartbeat(e) is true).GroupBy(DetectionInput.ServiceOf))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var beats = service.ToList();
            foreach (var (before, after) in beats.Zip(beats.Skip(1)))
            {
                var pause = after.Timestamp!.Value - before.Timestamp!.Value;
                if (pause > allowed)
                {
                    yield return new Finding(
                        $"No heartbeat of {service.Key} for {pause.TotalSeconds.ToString("N0", CultureInfo.InvariantCulture)} s",
                        "The service may have been stopped, or its records may be missing from the source.",
                        FindingSeverity.Warning, FindingBasis.Observed) { Service = service.Key }.WithEvidence([before, after]);
                }
            }
        }
    }
}
