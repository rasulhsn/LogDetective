using System.Text;
using static LogDetective.Infrastructure.Tests.Quality.QualityLab;

namespace LogDetective.Infrastructure.Tests.Quality;

/// <summary>
/// Logs as common systems write them. Everything is invented; the same number always gives the same text. Each system comes
/// in the form that its library writes by default or after a usual setup, with the weaknesses that this form really has.
/// </summary>
internal static class SyntheticLogs
{
    private static readonly string[] Routes = ["/api/orders", "/api/orders/{id}", "/api/customers/{id}", "/api/cart"];

    /// <summary>The console logger of ASP.NET Core with its default settings, redirected to a file: no time, two lines per record.</summary>
    public static string AspNetCoreConsole(int count) => Lines(count, i => (i % 8) switch
    {
        0 => $"info: Microsoft.AspNetCore.Hosting.Diagnostics[1]\n      Request starting HTTP/1.1 GET http://localhost:5000{Route(i)} - - -",
        7 => $"fail: Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware[1]\n      An unhandled exception has occurred while executing the request.\n      System.InvalidOperationException: Sequence contains no elements\n         at System.Linq.ThrowHelper.ThrowNoElementsException()\n         at Shop.Orders.Get(Int32 id) in /src/Orders.cs:line 31",
        1 or 2 or 3 => $"info: Shop.Orders.OrderService[0]\n      Loaded order {i * 7} with {i % 5} items",
        _ => $"info: Microsoft.AspNetCore.Hosting.Diagnostics[2]\n      Request finished HTTP/1.1 GET http://localhost:5000{Route(i)} - 200 - application/json {(i % 90) + 1.25}ms",
    });

    /// <summary>ASP.NET Core with Serilog, compact JSON and request logging: a good setup.</summary>
    public static string Serilog(int count, string service = "shop-api") => Lines(count, i =>
    {
        var (request, step) = (i / 4, i % 4);
        var context = $"\"@tr\":\"{Hex(request, 32)}\",\"@sp\":\"{Hex(request, 16)}\",\"service.name\":\"{service}\",\"deployment.environment\":\"production\",\"service.version\":\"4.2.0\",\"host.name\":\"web-{request % 2}\",\"RequestPath\":\"{Route(request)}\"";
        var time = Stamp((request * 0.9) + (step * 0.0137), "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'");
        var fails = request % 25 == 24;
        return step switch
        {
            0 => $"{{\"@t\":\"{time}\",\"@mt\":\"Handling request {{RequestPath}} for customer {{CustomerId}}\",\"@l\":\"Information\",\"CustomerId\":{request % 300},\"EventId\":{{\"Id\":100}},\"ActionName\":\"GetOrder\",{context}}}",
            1 => $"{{\"@t\":\"{time}\",\"@mt\":\"Loaded order {{OrderId}} with {{ItemCount}} items\",\"@l\":\"Information\",\"OrderId\":{request * 7},\"ItemCount\":{request % 5},\"EventId\":{{\"Id\":210}},\"ActionName\":\"GetOrder\",{context}}}",
            2 when fails => $"{{\"@t\":\"{time}\",\"@mt\":\"Payment for order {{OrderId}} was declined\",\"@l\":\"Error\",\"@x\":\"Shop.PaymentException: Card declined by the bank\\n   at Shop.Payments.Charge(Order order) in /src/Payments.cs:line 88\\n   at Shop.Orders.Pay(Int32 id) in /src/Orders.cs:line 40\",\"OrderId\":{request * 7},\"EventId\":{{\"Id\":911}},\"ActionName\":\"GetOrder\",{context}}}",
            2 => $"{{\"@t\":\"{time}\",\"@mt\":\"Price of order {{OrderId}} is {{Total}}\",\"@l\":\"Information\",\"OrderId\":{request * 7},\"Total\":{request % 90}.5,\"EventId\":{{\"Id\":220}},\"ActionName\":\"GetOrder\",{context}}}",
            _ => $"{{\"@t\":\"{time}\",\"@mt\":\"HTTP {{RequestMethod}} {{RequestPath}} responded {{StatusCode}} in {{ElapsedMs}} ms\",\"@l\":\"Information\",\"RequestMethod\":\"GET\",\"StatusCode\":{(fails ? 402 : 200)},\"ElapsedMs\":{(request % 80) + 3}.25,\"EventId\":{{\"Id\":101}},\"ActionName\":\"GetOrder\",{context}}}",
        };
    });

    /// <summary>A consumer in Java that writes text through Logback. Message IDs are only in the text, redeliveries are common.</summary>
    public static string KafkaConsumer(int count) => Lines(count, i => $"{Stamp(i * 0.31, "yyyy-MM-dd HH:mm:ss,fff")} [kafka-consumer-{i % 3}] " + (i % 6) switch
    {
        0 => $"INFO  c.shop.billing.OrderListener - Received message from topic orders partition={i % 12} offset={i * 3}",
        1 => $"DEBUG c.shop.billing.OrderListener - Deserialized payload of {(i % 900) + 40} bytes",
        2 => $"INFO  c.shop.billing.InvoiceService - Creating invoice for order {i / 6}",
        3 when i % 60 == 3 => $"WARN  c.shop.billing.OrderListener - Redelivery of message, attempt 2 of 5",
        3 => $"INFO  c.shop.billing.InvoiceService - Invoice {i / 6} saved",
        4 => $"DEBUG o.a.k.c.c.internals.ConsumerCoordinator - Committed offset {i * 3} for partition orders-{i % 12}",
        _ => $"INFO  c.shop.billing.OrderListener - Done",
    });

    /// <summary>A consumer that follows a message from another service and writes JSON.</summary>
    public static string RabbitConsumer(int count) => Lines(count, i =>
    {
        var (message, step) = (i / 3, i % 3);
        (string, object?)[] context =
        [
            ("service", "mailer"), ("version", "1.9.1"), ("environment", "production"), ("queue", "order-mails"), ("message_id", $"m-{message}"), ("causation_id", $"m-{message - 1}"), ("trace_id", Hex(message, 32)), ("operation", "SendOrderMail"),
        ];
        return Json((message * 0.7) + (step * 0.0213), step switch { 0 => "Received message from the queue", 1 => "Rendered the mail", _ => "Message acknowledged" }, "Information",
            [.. context, .. step == 2 ? new (string, object?)[] { ("duration_ms", (message % 50) + 20) } : [], .. step == 1 ? new (string, object?)[] { ("template", Drop), ("mail_size", 2_000 + (message % 700)) } : []]);
    });

    /// <summary>An application from 2009: German dates, own words for levels, no identifiers, no service name.</summary>
    public static string Legacy(int count) => Lines(count, i => $"{Stamp(i * 2, "yyyy-MM-dd HH:mm:ss")} " + (i % 7) switch
    {
        0 => $"INFO  MOD_ORDER  start",
        1 => $"INFO  MOD_ORDER  reading file C:\\DATA\\IN\\{i}.DAT",
        2 => $"INFO  MOD_ORDER  user MEIER logged in, password=S0mmer2o09",
        3 => $"ERROR MOD_ORDER  Error occurred",
        4 => $"INFO  MOD_ORDER  record {i} ok",
        5 => $"INFO  MOD_ORDER  value is null",
        _ => $"INFO  MOD_ORDER  end",
    });

    /// <summary>Records of an OpenTelemetry collector (file exporter with one record per line).</summary>
    public static string OpenTelemetry(int count) => Lines(count, i =>
    {
        var (trace, step) = (i / 3, i % 3);
        var time = ((T0 - DateTimeOffset.UnixEpoch).Ticks * 100) + (long)(((trace * 1.1) + (step * 0.0071)) * 1e9);
        return $"{{\"resourceLogs\":[{{\"resource\":{{\"attributes\":[{Attribute("service.name", "checkout")},{Attribute("service.version", "0.8.3")},{Attribute("deployment.environment.name", "production")},{Attribute("host.name", $"node-{trace % 2}")}]}}," +
               $"\"scopeLogs\":[{{\"scope\":{{\"name\":\"checkout\"}},\"logRecords\":[{{\"timeUnixNano\":\"{time}\",\"observedTimeUnixNano\":\"{time + 2_000_000}\",\"severityNumber\":{(step == 2 && trace % 20 == 0 ? 17 : 9)},\"severityText\":\"{(step == 2 && trace % 20 == 0 ? "ERROR" : "INFO")}\"," +
               $"\"body\":{{\"stringValue\":\"{step switch { 0 => "Checkout started", 1 => "Stock reserved", _ => trace % 20 == 0 ? "Checkout failed: the warehouse did not answer" : "Checkout completed" }}\"}}," +
               $"\"attributes\":[{Attribute("cart.items", trace % 9)},{Attribute("order.id", trace)}],\"traceId\":\"{Hex(trace, 32)}\",\"spanId\":\"{Hex(trace, 16)}\"}}]}}]}}]}}";

        static string Attribute(string name, object value) => value is int number ? $"{{\"key\":\"{name}\",\"value\":{{\"intValue\":\"{number}\"}}}}" : $"{{\"key\":\"{name}\",\"value\":{{\"stringValue\":\"{value}\"}}}}";
    });

    /// <summary>A Java service whose exceptions have causes.</summary>
    public static string JavaExceptions(int count) => Lines(count, i => $"{Stamp(i * 0.4, "yyyy-MM-dd HH:mm:ss.fff")} " + (i % 5) switch
    {
        0 => $"ERROR [http-nio-8080-exec-{i % 4}] c.s.OrderController : Could not store order {i}\n" +
             $"org.springframework.dao.DataAccessResourceFailureException: Unable to acquire JDBC connection\n\tat org.springframework.orm.jpa.Translate.convert(Translate.java:276)\n\tat com.shop.OrderController.save(OrderController.java:{(i % 9) + 40})\n" +
             "Caused by: java.sql.SQLTransientConnectionException: HikariPool-1 - Connection is not available, request timed out after 30000ms\n\tat com.zaxxer.hikari.pool.HikariPool.getConnection(HikariPool.java:213)\n\t... 42 more",
        1 => $"WARN  [http-nio-8080-exec-{i % 4}] com.zaxxer.hikari.pool.PoolBase : Pool is nearly exhausted (active={i % 10}, idle=0)",
        _ => $"INFO  [http-nio-8080-exec-{i % 4}] c.s.OrderController : Stored order {i} for customer {i % 77}",
    });

    /// <summary>A scheduled job that stops without a word in every fifth run.</summary>
    public static string BackgroundWorker(int count) => Lines(count, i =>
    {
        var (run, step) = (i / 5, i % 5);
        (string, object?)[] context = [("service", "nightly-import"), ("version", "2.3.0"), ("host", "worker-1"), ("job", "ImportPrices"), ("correlation_id", $"run-{run}")];
        var at = (run * 60) + (step * 1.713);
        return step switch
        {
            0 => Json(at, "Job started", fields: context),
            4 when run % 5 == 4 => Json(at, "Reading the next page", fields: [.. context, ("page", 4)]),
            4 => Json(at, "Job completed", fields: [.. context, ("duration_ms", 6_852), ("rows", run * 11)]),
            _ => Json(at, "Reading the next page", fields: [.. context, ("page", step)]),
        };
    });

    /// <summary>A gateway, an order service and a payment service that handle the same requests. The payment service lost the trace.</summary>
    public static Dictionary<string, string> Microservices(int requests)
    {
        var (gateway, orders, payments) = (new StringBuilder(), new StringBuilder(), new StringBuilder());
        for (var r = 0; r < requests; r++)
        {
            var at = r * 0.83;
            var trace = Hex(r, 32);
            (string, object?)[] Context(string service, string span, string? parent) =>
                [("service", service), ("version", "3.1"), ("environment", "production"), ("trace_id", trace), ("span_id", span), ("parent_span_id", parent ?? Drop), ("operation", "PlaceOrder")];

            var (root, child) = ("a" + Hex(r, 15), "b" + Hex(r, 15));
            gateway.Append(Json(at, "Request received", fields: [.. Context("gateway", root, null), ("http.method", "POST"), ("path", "/orders")])).Append('\n');
            orders.Append(Json(at + 0.0113, $"Placing order {r}", fields: [.. Context("orders", child, root), ("orderId", r)])).Append('\n');
            payments.Append(Json(at + 0.0221, "Charging the card", fields: [("service", "payments"), ("version", "0.9"), ("environment", "production"), ("order_id", r), ("amount", r % 6 == 0 ? $"{r}.50" : r + 0.5)])).Append('\n');
            orders.Append(Json(at + 0.0672, $"Order {r} was placed", fields: [.. Context("orders", child, root), ("orderId", r)])).Append('\n');
            gateway.Append(Json(at + 0.0791, "Request finished", fields: [.. Context("gateway", root, null), ("http.method", "POST"), ("path", "/orders"), ("status_code", 201), ("duration_ms", 79.1)])).Append('\n');
        }

        return new() { ["gateway"] = gateway.ToString(), ["orders"] = orders.ToString(), ["payments"] = payments.ToString() };
    }

    private static string Route(int number) => Routes[number % Routes.Length].Replace("{id}", (number * 7).ToString(), StringComparison.Ordinal);
}
