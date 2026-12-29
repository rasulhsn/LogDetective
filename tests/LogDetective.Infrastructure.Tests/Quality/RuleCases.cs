using LogDetective.Application.Quality;
using LogDetective.Domain.Quality;
using static LogDetective.Infrastructure.Tests.Quality.QualityLab;

namespace LogDetective.Infrastructure.Tests.Quality;

/// <param name="Bad">Logs by service in which the rule must find something.</param>
/// <param name="Good">Logs that the rule must check without a finding. Null: it cannot pass, only be not applicable.</param>
internal sealed record RuleCase(string RuleId, Dictionary<string, string> Bad, Dictionary<string, string> Good)
{
    public QualityProfile Profile { get; init; } = QualityProfiles.General;
}

/// <summary>For every built-in rule a log that breaks it and one that does not. A rule without a case fails a test.</summary>
internal static class RuleCases
{
    private const int N = 60;
    private const string Stack = "System.InvalidOperationException: Card declined\\n   at Shop.Pay.Charge(Order order) in Pay.cs:line 4\\n   at Shop.Api.Post() in Api.cs:line 9";

    private static readonly QualityProfile Expecting = QualityProfiles.General;

    public static IReadOnlyList<RuleCase> All { get; } =
    [
        Case("TIME-001", i => Json(i, "Order accepted", fields: ("timestamp", i % 2 == 0 ? Drop : Stamp(i))), Fine),
        Case("TIME-002", i => Json(i, "Order accepted", fields: ("timestamp", i % 2 == 0 ? "2026-13-45 99:10:00" : Stamp(i))), Fine),
        Case("TIME-003", i => Json(i, "Order accepted", fields: ("timestamp", Stamp(i, "yyyy-MM-dd'T'HH:mm:ss.fff"))), Fine),
        Case("TIME-004", i => Json(i, "Order accepted", fields: ("timestamp", Stamp(i, i % 3 == 0 ? "yyyy-MM-dd'T'HH:mm:ss.fff" : "yyyy-MM-dd'T'HH:mm:ss.fff'Z'"))), Fine),
        Case("TIME-005", i => Json(i, "Order accepted", fields: ("timestamp", Stamp(i, i % 3 == 0 ? "yyyy/MM/dd HH:mm:ss.fff" : "yyyy-MM-dd'T'HH:mm:ss.fff'Z'"))), Fine),
        Case("TIME-006", i => Json(i, "Order accepted", fields: ("timestamp", Stamp(i, "MM'/'dd'/'yyyy HH:mm:ss.fff"))), i => $"{Stamp(i, "yyyy-MM-dd HH:mm:ss.fff")} INFO Order accepted"),
        Case("TIME-007", i => Json(i, "Order accepted", fields: ("timestamp", Stamp(i, "yyyy-MM-dd'T'HH:mm:ss'Z'"))), i => Json(i * 1.013, "Order accepted")),
        Case("TIME-008", i => Json(i + (i % 4 == 0 ? 90 * 86_400 : 0), "Order accepted"), Fine),
        Case("TIME-009", i => Json(i < 5 ? i * 0.013 : 0.123, "Order accepted"), i => Json(i * 0.013, "Order accepted"), 200),
        Case("TIME-010", i => Json(i - (i % 3 == 0 ? 30 : 0), "Order accepted"), Fine),
        new("TIME-011", Clocks(5), Clocks(0)),
        Case("TIME-012", i => Json(i, "Order accepted", fields: ("ingested_at", Stamp(i + 600))), i => Json(i, "Order accepted", fields: ("ingested_at", Stamp(i + 1)))),

        Case("STR-001", i => $"{Stamp(i)} INFO Order accepted", Fine),
        Case("STR-002", i => i % 5 == 0 ? Json(i, "Order accepted")[..40] : Json(i, "Order accepted"), Fine),
        new("STR-003", Two(i => Json(i, "Order accepted", fields: ("orderId", i)), i => Json(i, "Order billed", fields: [("order_id", i), ("service", "billing")])),
            Two(i => Json(i, "Order accepted", fields: ("orderId", i)), i => Json(i, "Order billed", fields: [("orderId", i), ("service", "billing")]))),
        Case("STR-004", i => Json(i, "x", fields: [("orderId", i), ("customerName", "a"), ("item_count", 2), ("ship_date", "b"), ("TotalPrice", 3), ("taxRate", 4)]),
            i => Json(i, "x", fields: [("orderId", i), ("customerName", "a"), ("itemCount", 2), ("shipDate", "b"), ("totalPrice", 3), ("taxRate", 4)])),
        Case("STR-005", i => Json(i, "x", fields: ("amount", i % 4 == 0 ? "12.50" : 12.5)), i => Json(i, "x", fields: ("amount", 12.5))),
        Case("STR-006", i => Json(i, "x", fields: ("tenant", i % 2 == 0 ? "a" : Drop)), i => Json(i, "x", fields: ("tenant", "a"))) with { Profile = Expects(new ExpectedField("tenant")) },
        Case("STR-007", i => Json(i, "x", fields: ("tenant", "a")), i => Json(i, "x", fields: ("tenant", 7))) with { Profile = Expects(new ExpectedField("tenant", ExpectedType.Number)) },
        Case("STR-008", i => Json(i, "x", fields: [("coupon", i % 10 == 0 ? "A" : null), ("note", "")]), i => Json(i, "x", fields: [("coupon", i % 10 == 0 ? null : "A"), ("note", "n")])),
        Case("STR-009", i => Json(i, "x").Replace("{", "{\"order\":1,\"order\":2,", StringComparison.Ordinal), Fine),
        Case("STR-010", i => Json(i, "x", fields: ("data", new Dictionary<string, object> { [$"k{i % 12}"] = 1, [$"m{i % 7}"] = 2 })), i => Json(i, "x", fields: ("data", new { a = 1, b = 2 }))),
        Case("STR-011", i => Json(i, "x", fields: [("region", i < 120 ? Drop : "eu"), ("zone", i < 120 ? "a" : Drop)]), i => Json(i, "x", fields: [("region", "eu"), ("zone", "a")]), 240),
        Case("STR-012", i => Json(i, "x", fields: [("host", i % 2 == 0 ? "a" : "b"), ("region", i % 2 == 0 ? "eu" : Drop)]), i => Json(i, "x", fields: [("host", i % 2 == 0 ? "a" : "b"), ("region", "eu")]), 120),
        Case("STR-013", i => Json(i, "x", fields: ("customers", new Dictionary<string, object> { [$"c{i * 7919}"] = 1 })), i => Json(i, "x", fields: ("customers", new { count = 1 })), 200),
        Case("STR-014", i => Json(i, "x", fields: ("details", "{\"order\":17,\"state\":\"new\"}")), i => Json(i, "x", fields: ("details", new { order = 17, state = "new" }))),
        Case("STR-015", i => i % 4 == 0 ? $"{Stamp(i)} INFO Order accepted" : Json(i, "Order accepted", fields: ("service", Drop)), i => Json(i, "Order accepted", fields: ("service", Drop))),
        Case("STR-016", i => Json(i, $"Order {i} accepted"), i => Json(i, $"Order {i} accepted", fields: ("orderId", i))),

        Case("COR-001", i => Json(i, "x", fields: ("http.method", "GET")), i => Json(i, "x", fields: [("http.method", "GET"), ("trace_id", Hex(i, 32))])),
        Case("COR-002", i => Json(i, "x", fields: ("request_id", $"r{i}")), i => Json(i, "x", fields: ("trace_id", Hex(i, 32)))) with { Profile = Expects(new ExpectedField("trace_id")) },
        Case("COR-003", i => Json(i, "x", fields: ("trace_id", Hex(i, 32))), i => Json(i, "x", fields: [("trace_id", Hex(i, 32)), ("span_id", Hex(i, 16))])) with { Profile = Expects(new ExpectedField("span_id")) },
        Case("COR-004", i => Json(i, "x", fields: ("trace_id", $"T-{i}")), i => Json(i, "x", fields: ("trace_id", Hex(i, 32)))),
        Case("COR-005", i => Json(i, "x", fields: ("trace_id", i % 3 == 0 ? new string('0', 32) : Hex(i, 32))), i => Json(i, "x", fields: ("trace_id", Hex(i, 32)))),
        Case("COR-006", i => Json(i * 7_200, "x", fields: ("correlation_id", $"c{i % 2}")), i => Json(i, "x", fields: ("correlation_id", $"c{i / 2}"))),
        Case("COR-007", i => Span(i, 0, "0123456789abcdef"), i => Span(i, 0, null), 240),
        Case("COR-008", i => Json(i, "x", fields: [("correlation_id", $"c{i / 2}"), ("trace_id", Hex(i, 32))]), i => Json(i, "x", fields: [("correlation_id", $"c{i / 2}"), ("trace_id", Hex(i / 2, 32))])),
        new("COR-009", Two(i => Json(i, "x", fields: ("trace_id", Hex(i, 32))), i => Json(i, "y", fields: [("trace_id", Hex(i + 900, 32)), ("service", "billing")])),
            Two(i => Json(i, "x", fields: ("trace_id", Hex(i, 32))), i => Json(i, "y", fields: [("trace_id", Hex(i, 32)), ("service", "billing")]))),
        Case("COR-010", i => Json(i, "x", fields: [("topic", "orders"), ("trace_id", Hex(i, 32))]), i => Json(i, "x", fields: [("topic", "orders"), ("message_id", $"m{i}")])),
        Case("COR-011", i => Json(i, "x", fields: [("topic", "orders"), ("message_id", $"m{i}")]), i => Json(i, "x", fields: [("topic", "orders"), ("message_id", $"m{i}"), ("causation_id", $"m{i - 1}")]))
            with { Profile = Expects(new ExpectedField("causation_id")) },
        Case("COR-012", i => Span(i, 0, i % 4 == 1 ? "eeeeeeeeeeeeeeee" : null), i => Span(i, 0, null), 240),
        new("COR-013", Two(i => Json(i, "x", fields: ("trace_id", Hex(i, 32))), i => Json(i, "y", fields: ("service", "billing"))),
            Two(i => Json(i, "x", fields: ("trace_id", Hex(i, 32))), i => Json(i, "y", fields: [("trace_id", Hex(i, 32)), ("service", "billing")]))),

        Case("ERR-001", i => Json(i, "x", "Error", ("exception", new { type = "System.IO.IOException" })), Failing),
        Case("ERR-002", i => Json(i, "x", "Error", ("exception", new { message = "Disk is full", stacktrace = "   at Shop.Api.Post() in Api.cs:line 9" })), Failing),
        Case("ERR-003", i => Json(i, "x", "Error", ("exception", new { type = "System.IO.IOException", message = "Disk is full" })), Failing),
        Case("ERR-004", i => Json(i, "x", "Error", ("exception", $"{Real(Stack)}\n   at Shop.Data.Sa...")), Failing),
        Case("ERR-005", i => Json(i, "x", "Error", ("exception", "Shop.DbUpdateException: An error occurred while saving. See the inner exception for details.\n   at Shop.Data.Save() in Data.cs:line 9")),
            i => Json(i, "x", "Error", ("exception", "Shop.DbUpdateException: An error occurred while saving. See the inner exception for details.\n ---> System.TimeoutException: Too slow\n   at Shop.Data.Open()\n   --- End of inner exception stack trace ---\n   at Shop.Data.Save() in Data.cs:line 9"))),
        Case("ERR-006", i => Json(i, i % 2 == 0 ? "Charging failed" : "Request failed", "Error", [("trace_id", Hex(i / 2, 32)), ("exception", Real(Stack))]), i => Json(i, "Charging failed", "Error", [("trace_id", Hex(i, 32)), ("exception", Real(Stack))])),
        Case("ERR-007", i => Json(i, "x", "Error"), i => Json(i, "x", "Error", ("trace_id", Hex(i, 32)))),
        Case("ERR-008", i => Json(i, "An unexpected error occurred.", "Error"), i => Json(i, $"Could not charge order {i}: the card was declined", "Error")),
        Case("ERR-009", i => Json(i, "Could not reach the server", "Error"), i => Json(i, $"Could not reach the server after {i} attempts", "Error")),
        Case("ERR-010", i => (i % 3) switch { 0 => $"{Stamp(i)} [Error] Charging failed", 1 => "System.IO.IOException: Disk is full", _ => $"{Stamp(i)}    at Shop.Api.Post() in Api.cs:line 9" }, i => Json(i, "x", "Error", ("exception", Real(Stack)))),

        Case("SEV-001", i => Json(i, "x", fields: ("level", i % 2 == 0 ? Drop : "Information")), Fine),
        Case("SEV-002", i => Json(i, "x", i % 3 == 0 ? "AUDIT" : "Information"), Fine),
        Case("SEV-003", i => Json(i, "x", i % 3 == 0 ? "WARN" : "Warning"), i => Json(i, "x", "Warning")),
        Case("SEV-004", i => Json(i, "x", i % 2 == 0 ? "Debug" : "Information"), Fine),
        Case("SEV-005", i => Json(i, "x", i % 2 == 0 ? "Error" : "Information"), Fine),
        Case("SEV-006", i => Json(i, "x", i % 2 == 0 ? "Information" : "Error", ("exception", Real(Stack))), Failing),
        Case("SEV-007", i => Json(i, $"Order {i} was rejected", i % 2 == 0 ? "Warning" : "Error"), i => Json(i, $"Order {i} was rejected", "Warning")),
        Case("SEV-008", i => Json(i, "x", i > 120 && i % 3 == 0 ? "Error" : "Information"), i => Json(i, "x", i % 10 == 0 ? "Error" : "Information"), 240),

        Secret("SEC-001", "login failed, password=Tr0ub4dor&3x"),
        Secret("SEC-002", "calling with api_key=9f8e7d6c5b4a39281706f5e4d3c2b1a0"),
        Secret("SEC-003", "access_token=ya29.a0AfH6SMBx7Kq2Wn9dLr"),
        Secret("SEC-004", "refresh_token=1//0gLxK9vQ2mZrTbYcNdRe"),
        Secret("SEC-005", "Authorization: Basic c2hvcDpTM2NyM3RQYXNz"),
        Secret("SEC-006", "token eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiI0MiIsIm5hbWUiOiJKYW5lIn0.dBjftJeZ4CVPmB92K27uhbUJU1p1r_wW1gFWFOEjXk"),
        Secret("SEC-007", "Server=db1;Database=shop;User Id=app;Password=Zx9!kLm2Qp;"),
        Secret("SEC-008", "Cookie: session_id=s3k9dLq2ZxVb7NmWt5Rp"),
        Secret("SEC-009", "-----BEGIN RSA PRIVATE KEY----- MIIEpAIBAAKCAQEAx7Vb3nKd"),
        Secret("SEC-010", "GET https://api.contoso.com/v1/orders?sig=Kj8sH2nQpZ7rTb5x&page=2"),
        Secret("SEC-011", "member card 7788-AB-9911") with { Profile = QualityProfiles.General with { SensitivePatterns = [new SensitivePattern("Member card", @"\b\d{4}-[A-Z]{2}-\d{4}\b")] } },
        Secret("PII-001", "mail sent to jane.doe@contoso.com"),
        Secret("PII-002", "calling back phone=+49 30 901820 44"),
        Secret("PII-003", "paid with card 4539 1488 0343 6467"),
        Secret("PII-004", "customer ssn=536-90-4399"),

        Case("NOI-001", i => Json(i / 2, "Order accepted"), Fine),
        Case("NOI-002", i => Json(i * 0.01, $"Item {i} imported"), i => Json(i * 0.01, i % 2 == 0 ? $"Item {i} imported" : $"Row {i} skipped by filter"), 100),
        Case("NOI-003", i => Json(i, i % 10 == 0 ? Words(i / 10) : "Queue is empty"), i => Json(i, Words(i)), 100),
        Case("NOI-004", i => Json(i < 10 ? i * 60 : 900 + (i * 0.01), $"Connection {i} lost"), i => Json(i, $"Connection {i} lost"), 2_000),
        Case("NOI-005", i => Json(i, i % 3 == 0 ? $"Retrying in {i} s" : Words(i)), i => Json(i, Words(i))),
        Case("NOI-006", i => Json(i, "x", fields: ("path", i % 2 == 0 ? "/health" : "/orders")), i => Json(i, "x", fields: ("path", "/orders"))),
        Case("NOI-007", i => Json(i, "x", fields: ("items", Enumerable.Range(0, i % 4 == 0 ? 6_000 : 3).ToArray())), Fine),
        Case("NOI-008", i => Json(i, "x", fields: [("http.method", "POST"), ("request_body", "name=a")]), i => Json(i, "x", fields: ("http.method", "POST"))),
        Case("NOI-009", i => Json(i, "x", "Error", ("exception", "System.IO.IOException: Disk is full\n" + string.Join('\n', Enumerable.Range(0, 500).Select(l => $"   at Shop.Deep.Call{l}() in Deep.cs:line {l}")))), Failing),
        Case("NOI-010", i => Json(i, i % 2 == 0 ? "Waiting for work" : Words(i)), i => Json(i, $"Order {i} accepted", fields: ("orderId", i)), 100),

        Context("CTX-001", "service", [("service", Drop)], []),
        Context("CTX-002", "environment", [], [("environment", "production")]),
        Context("CTX-003", "version", [], [("version", "2.1.0")]),
        Context("CTX-004", "host", [], [("host", "web-1")]),
        Context("CTX-005", "container", [], [("container_id", "a1b2")]),
        Context("CTX-006", "operation", [("request_id", "r1")], [("request_id", "r1"), ("operation", "PlaceOrder")]),
        Context("CTX-007", "event_id", [], [("event_id", 1001)]),
        Context("CTX-008", "endpoint", [("http.method", "GET")], [("http.method", "GET"), ("path", "/orders")]),
        Context("CTX-009", "http_method", [("status_code", 200), ("path", "/orders")], [("status_code", 200), ("path", "/orders"), ("http.method", "GET")]),
        Context("CTX-010", "http_status", [("http.method", "GET"), ("duration_ms", 12)], [("http.method", "GET"), ("duration_ms", 12), ("status_code", 200)]),
        Case("CTX-011", i => Json(i, i % 2 == 0 ? "" : "Order accepted"), Fine),
        Case("CTX-012", i => Json(i, i % 2 == 0 ? "done" : "Order accepted"), Fine),
        Case("CTX-013", i => Json(i, i % 2 == 0 ? "Order {OrderId} accepted" : "Order accepted"), Fine),
        Case("CTX-014", i => Json(i, i % 2 == 0 ? "Customer is null" : "Order accepted"), Fine),
        Case("CTX-015", i => Json(i, "x", fields: ("duration", 35)), i => Json(i, "x", fields: ("duration_ms", 35))),
        Case("CTX-016", i => Json(i, new string('a', 180) + " the rest was..."), Fine),
        Case("CTX-017", i => Json(i, string.Join(' ', Enumerable.Repeat("word", 600))), Fine),
        Case("CTX-018", i => Json(i, Words(i), fields: ("event_id", 0)), i => Json(i, Words(i % 4), fields: ("event_id", 100 + (i % 4)))),
        Case("CTX-019", i => Json(i, string.Join(' ', Enumerable.Range(0, 3 + (i % 5)).Select(w => Letters((i * 31) + (w * 7_919))))), i => Json(i, $"Order {i} accepted"), 300),

        Operations("RDY-001", _ => ["Order received", "Checking stock"], _ => ["Order received", "Checking stock", "Order completed"]),
        Operations("RDY-002", _ => ["Checking stock", "Order completed"], _ => ["Order received", "Checking stock", "Order completed"]),
        Operations("RDY-003", _ => ["Order received", "!Stock is negative", "Checking price"], _ => ["Order received", "!Stock is negative", "Order rejected"]),
        Case("RDY-004", i => Json(i, "Order completed", fields: ("trace_id", Hex(i, 32))), i => Json(i, $"Order completed in {i} ms", fields: ("trace_id", Hex(i, 32)))),
        Case("RDY-005", i => Json(i * 0.5, "x", fields: [("trace_id", Hex(i / 2, 32)), ("http.method", "GET"), ("path", "/orders")]),
            i => Json(i * 0.5, "x", fields: [("trace_id", Hex(i / 2, 32)), ("http.method", "GET"), ("path", "/orders"), ("status_code", i % 2 == 0 ? Drop : 200)]), 200),
        Operations("RDY-006", _ => ["Order received", "Retrying the payment"], _ => ["Order received", "Retrying the payment", "Order completed"]),
        Case("RDY-007", i => Json(i, "x", fields: ("trace_id", Hex(i, 32))), i => Json(i, "x", fields: ("trace_id", Hex(i / 3, 32)))),
        Case("RDY-008", i => Json(i + (i > 100 ? 7_200 : 0), "x"), Fine, 200),
        Operations("RDY-009", i => ["Order received", i % 2 == 0 ? "Order shipped" : "Checking stock"], _ => ["Order received", "Order shipped"]),
    ];

    /// <summary>Different words without numbers, so every message has a pattern of its own.</summary>
    public static string Words(int number)
    {
        string[] a = ["red", "blue", "green", "small", "large", "fast", "slow", "old", "new", "cold"], b = ["cat", "dog", "tree", "house", "river", "cloud", "stone", "road", "lamp", "boat"], c = ["runs", "sleeps", "falls", "turns", "waits", "sings", "opens", "burns", "melts", "grows"];
        return $"The {a[number % 10]} {b[number / 10 % 10]} {c[number / 100 % 10]} today";
    }

    private static string Letters(int number) => string.Concat(Hex(number, 12).Select(c => (char)(char.IsAsciiDigit(c) ? c - '0' + 'k' : c)));

    private static string Fine(int i) => Json(i, "Order accepted");

    private static string Failing(int i) => Json(i, "x", "Error", ("exception", Real(Stack)));

    private static string Real(string text) => text.Replace("\\n", "\n", StringComparison.Ordinal);

    private static RuleCase Case(string rule, Func<int, string> bad, Func<int, string> good, int count = N) =>
        new(rule, new() { ["app"] = Lines(count, bad) }, new() { ["app"] = Lines(count, good) }) { Profile = Expecting };

    private static Dictionary<string, string> Two(Func<int, string> first, Func<int, string> second) => new() { ["orders"] = Lines(N, first), ["billing"] = Lines(N, second) };

    private static QualityProfile Expects(params ExpectedField[] fields) => QualityProfiles.General with { Id = "test", ExpectedFields = fields };

    private static RuleCase Context(string rule, string field, (string, object?)[] bad, (string, object?)[] good) =>
        Case(rule, i => Json(i, "Order accepted", fields: bad), i => Json(i, "Order accepted", fields: good)) with { Profile = Expects(new ExpectedField(field)) };

    private static RuleCase Secret(string rule, string message) => Case(rule, i => Json(i, i % 10 == 0 ? message : "Order accepted"), Fine);

    /// <summary>One operation every ten seconds with the given messages. "!" marks an error.</summary>
    private static RuleCase Operations(string rule, Func<int, string[]> bad, Func<int, string[]> good)
    {
        return new(rule, new() { ["app"] = Write(bad) }, new() { ["app"] = Write(good) });

        static string Write(Func<int, string[]> messages) => string.Join('\n', Enumerable.Range(0, N).SelectMany(o => messages(o).Select((m, i) =>
            Json((o * 10) + (i * 0.2), m.TrimStart('!'), m[0] == '!' ? "Error" : "Information", ("correlation_id", $"op-{o}")))));
    }

    /// <summary>Traces of four records in two spans: a root and a child.</summary>
    private static string Span(int i, double offset, string? parent)
    {
        var (trace, step) = (i / 4, i % 4);
        var root = Hex(trace, 16);
        var isChild = step is 1 or 2;
        object parentId = step is 0 or 3 ? Drop : parent ?? root;
        return Json((trace * 5) + (step * 0.1) + offset, "x", fields: [("trace_id", Hex(trace, 32)), ("span_id", isChild ? Hex(trace + 5_000, 16) : root), ("parent_span_id", parentId)]);
    }

    /// <summary>Calls of a gateway to a service whose clock is ahead.</summary>
    private static Dictionary<string, string> Clocks(double ahead)
    {
        return new() { ["gateway"] = Lines(120, i => Call(i, "gateway", 0, 0.06, null, "client", 'a')), ["orders"] = Lines(120, i => Call(i, "orders", 0.01 + ahead, 0.04, 'a', "server", 'b')) };

        static string Call(int i, string service, double at, double duration, char? parent, string kind, char id)
        {
            var start = ((T0 - DateTimeOffset.UnixEpoch).Ticks * 100) + (long)(((i * 1.0) + at + (i % 5 * 0.0004)) * 1e9);
            return Json(i + at, "call", fields:
            [
                ("service", service), ("trace_id", Hex(i, 32)), ("span_id", id + Hex(i, 15)), ("parent_span_id", parent is { } p ? p + Hex(i, 15) : Drop), ("span.kind", kind),
                ("start_time_unix_nano", start), ("end_time_unix_nano", start + (long)(duration * 1e9)),
            ]);
        }
    }
}
