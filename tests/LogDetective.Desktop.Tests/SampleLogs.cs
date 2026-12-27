using System.IO;
using System.Text.Json;

namespace LogDetective.Desktop.Tests;

/// <summary>Reproducible logs of a small shop: four services, traces with spans, failures, retries and lost events.</summary>
internal static class SampleLogs
{
    public static readonly DateTimeOffset Start = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    public const int Orders = 60;

    public static IReadOnlyList<string> Write(string folder)
    {
        Directory.CreateDirectory(folder);
        var random = new Random(7);
        var files = new Dictionary<string, List<(DateTimeOffset Time, string Line)>>();
        for (var i = 0; i < Orders; i++)
        {
            var t = Start.AddSeconds((i * 20) + random.Next(5));
            var trace = Guid.Parse($"00000000-0000-4000-8000-{i:000000000000}").ToString("N");
            var order = $"ORD-{1000 + i}";
            var fails = i % 9 == 4;
            var lost = i % 13 == 6;
            var retries = i % 11 == 5 ? 3 : 1;
            var total = fails ? 900 : 300 + random.Next(300);
            Span("gateway", "a1", null, 0, total, "Information", $"HTTP POST /orders for {order}", order);
            Span("orders", "b1", "a1", 20, total - 40, "Information", $"Order {order} received", order);
            for (var r = 0; r < retries; r++)
            {
                Span("payments", $"c{r + 1}", "b1", 60 + (r * 70), 60, retries > 1 && r < retries - 1 ? "Warning" : "Information", $"Payment started for {order}", order);
            }

            if (fails)
            {
                Span("payments", "c9", "b1", 300, 500, "Error", $"Payment failed for {order}: gateway timeout", order, "System.TimeoutException");
                continue;
            }

            Log("payments", 280, "Information", $"Payment completed for {order}", order, null);
            if (!lost)
            {
                Span("shipping", "d1", "b1", 290, 50, "Information", $"Order {order} shipped", order);
            }

            void Span(string service, string span, string? parent, int offset, int duration, string level, string message, string id, string? exception = null) =>
                Write(service, offset + duration, level, message, id, exception, new()
                {
                    ["traceId"] = trace, ["spanId"] = $"{i:x8}000000{span}", ["parentSpanId"] = parent is null ? null : $"{i:x8}000000{parent}",
                    ["start_time_unix_nano"] = Nano(t.AddMilliseconds(offset)), ["end_time_unix_nano"] = Nano(t.AddMilliseconds(offset + duration)),
                });

            void Log(string service, int offset, string level, string message, string id, string? exception) =>
                Write(service, offset, level, message, id, exception, new() { ["traceId"] = trace });

            void Write(string service, int offset, string level, string message, string id, string? exception, Dictionary<string, object?> extra)
            {
                var time = t.AddMilliseconds(offset);
                var record = new Dictionary<string, object?>
                {
                    ["timestamp"] = time.ToString("O"), ["level"] = level, ["service"] = service, ["message"] = message, ["correlationId"] = id, ["customer"] = $"C{i % 7}",
                };
                foreach (var (key, value) in extra.Where(e => e.Value is not null))
                {
                    record[key] = value;
                }

                if (exception is not null)
                {
                    record["exception"] = $"{exception}: The operation has timed out.\n   at Shop.Payments.Charge()";
                }

                (files.TryGetValue(service, out var lines) ? lines : files[service] = []).Add((time, JsonSerializer.Serialize(record)));
            }
        }

        return files.Select(f =>
        {
            var path = Path.Combine(folder, f.Key + ".jsonl");
            File.WriteAllLines(path, f.Value.OrderBy(l => l.Time).Select(l => l.Line));
            return path;
        }).ToList();
    }

    private static long Nano(DateTimeOffset time) => (time - DateTimeOffset.UnixEpoch).Ticks * 100;
}
