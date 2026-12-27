using System.IO;
using System.Globalization;
using System.Text;

namespace LogDetective.Benchmarks;

/// <summary>
/// Log files of any size that are the same on every computer: everything comes from a small random generator with a fixed
/// start value. Four services handle orders; every order is one trace of eight records, some fail and are retried.
/// </summary>
public static class Dataset
{
    public static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly string[] Services = ["gateway", "orders", "payments", "shipping"];
    private static readonly string[] Customers = ["Leyla", "Orxan", "Müller", "O'Neil", "Søren", "Иван"];

    public static string TraceId(long order) => Mix((ulong)order).ToString("x16", CultureInfo.InvariantCulture) + Mix((ulong)order + 1_000_003).ToString("x16", CultureInfo.InvariantCulture);

    public static async Task<long> WriteAsync(string path, bool json, long bytes)
    {
        await using var writer = new StreamWriter(path, append: false, new UTF8Encoding(false), 1 << 20);
        long records = 0;
        long size = 0;
        for (long order = 0; size < bytes; order++)
        {
            var random = Mix((ulong)order * 31 + 7);
            var time = Start.AddMilliseconds(order * 40);
            var trace = TraceId(order);
            var failed = random % 200 == 0;
            for (var step = 0; step < 8; step++, records++)
            {
                var service = Services[step / 2];
                var span = Mix((ulong)((order * 8) + step)).ToString("x16", CultureInfo.InvariantCulture);
                time = time.AddMilliseconds(1 + ((random >> step) % 30));
                var stamp = time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
                var error = failed && step == 5;
                var level = error ? "Error" : step == 3 && random % 50 == 1 ? "Warning" : step % 2 == 0 ? "Information" : "Debug";
                var customer = Customers[random % (ulong)Customers.Length];
                var message = error ? $"Payment of order {order} failed" : step % 2 == 0 ? $"{service} received order {order} of {customer}" : $"{service} finished order {order} in {5 + (random % 90)} ms";
                var line = json
                    ? $$"""{"@timestamp":"{{stamp}}","level":"{{level}}","service":"{{service}}","message":"{{message}}","traceId":"{{trace}}","spanId":"{{span}}","orderId":{{order}},"amount":{{(random % 100_000) / 100.0:F2}},"region":"eu-{{random % 4}}"{{(error ? ",\"exception\":\"System.TimeoutException: The payment provider did not answer\\n   at Shop.Payments.Charge(Order order)\"" : string.Empty)}}}"""
                    : $"{stamp} [{level}] {message} service={service} trace_id={trace} span_id={span}{(error ? "\nSystem.TimeoutException: The payment provider did not answer\n   at Shop.Payments.Charge(Order order)" : string.Empty)}";
                await writer.WriteLineAsync(line);
                size += Encoding.UTF8.GetByteCount(line) + Environment.NewLine.Length;
            }
        }

        return records;
    }

    /// <summary>SplitMix64: a good mixture without state.</summary>
    private static ulong Mix(ulong value)
    {
        value += 0x9E3779B97F4A7C15UL;
        value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
        value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
        return value ^ (value >> 31);
    }
}
