using System.IO;
using System.Text.Json;

namespace LogDetective.Desktop.Tests;

/// <summary>Logs of a small shop with known defects: an old version with many of them and a new one with few.</summary>
internal static class QualityLogs
{
    /// <summary>Values that must never appear on the page, in a report or in a saved result. All of them are invented.</summary>
    public static readonly IReadOnlyList<string> Secrets = ["Tr0ub4dor&3-xyz", "sunny.meadow@mail-example.net", "AKIAQ7ZK3M9PLT2RVW8D"];

    public static readonly DateTimeOffset Start = new(2026, 12, 2, 8, 0, 0, TimeSpan.Zero);

    public const int Records = 600;

    public static string WriteOld(string folder) => Write(Path.Combine(folder, "shop-old.jsonl"), i =>
    {
        var service = i % 3 == 0 ? "billing" : "basket";
        var record = Base(i, service, "1.4.0");
        switch (i % 10)
        {
            case 0:
                record["message"] = $"Login of user {i} with password={Secrets[0]}";
                break;
            case 1:
                record["message"] = "Something went wrong";
                record["level"] = "Error";
                break;
            case 2:
                record["message"] = $"Mail sent to {Secrets[1]}";
                break;
            case 3 when i % 60 == 3:
                record["message"] = $"Upload uses {Secrets[2]}";
                break;
            default:
                record["message"] = "Polling the queue";
                record["level"] = "Debug";
                break;
        }

        // The same field has two types, and most records have no trace.
        record["quantity"] = i % 2 == 0 ? i : (object)$"{i} pieces";
        if (i % 5 != 0)
        {
            record.Remove("traceId");
        }

        return record;
    });

    public static string WriteNew(string folder) => Write(Path.Combine(folder, "shop-new.jsonl"), i =>
    {
        var record = Base(i, i % 3 == 0 ? "billing" : "basket", "2.0.0");
        record["quantity"] = i;
        record["orderId"] = $"ORD-{i}";
        record["durationMs"] = 20 + (i % 50);
        record["message"] = i % 2 == 0 ? $"Order ORD-{i} accepted with {i % 9} items" : $"Stock of item {i} reserved for ORD-{i}";
        return record;
    });

    private static Dictionary<string, object?> Base(int i, string service, string version) => new()
    {
        ["timestamp"] = Start.AddSeconds(i * 3).ToString("O"), ["level"] = "Information", ["service"] = service, ["version"] = version, ["environment"] = "test",
        ["traceId"] = $"4bf92f3577b34da6a3ce92{i:x10}", ["message"] = string.Empty,
    };

    private static string Write(string path, Func<int, Dictionary<string, object?>> create)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, Enumerable.Range(0, Records).Select(i => JsonSerializer.Serialize(create(i))));
        return path;
    }
}
