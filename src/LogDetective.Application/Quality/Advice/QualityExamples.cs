namespace LogDetective.Application.Quality;

/// <summary>
/// A recommendation written as code. It shows a typical cause, not the code of the user: only log records are known here.
/// </summary>
public sealed record CodeExample(string Framework, QualityTopic Topic, string Before, string After);

/// <summary>One short example per topic and logging library.</summary>
public static class QualityExamples
{
    /// <summary>Must stand next to every example.</summary>
    public const string Disclaimer = "Recommendation. The code is a general example: Log Detective sees only the log records, not the source code that wrote them.";

    private static readonly CodeExample[] Examples =
    [
        // Microsoft.Extensions.Logging
        new(FrameworkHints.Microsoft, QualityTopic.Time,
            """logging.AddJsonConsole(o => o.TimestampFormat = "HH:mm:ss ");""",
            """
            logging.AddJsonConsole(o =>
            {
                o.UseUtcTimestamp = true;
                o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
            });
            """),
        new(FrameworkHints.Microsoft, QualityTopic.StructuredValues,
            """logger.LogInformation($"Order {orderId} completed");""",
            """logger.LogInformation("Order {OrderId} completed", orderId);"""),
        new(FrameworkHints.Microsoft, QualityTopic.Correlation,
            """logging.AddJsonConsole();""",
            """
            logging.Configure(o => o.ActivityTrackingOptions =
                ActivityTrackingOptions.TraceId | ActivityTrackingOptions.SpanId);
            logging.AddJsonConsole(o => o.IncludeScopes = true);
            """),
        new(FrameworkHints.Microsoft, QualityTopic.Exceptions,
            """catch (Exception ex) { logger.LogError(ex.Message); }""",
            """
            catch (Exception ex)
            {
                logger.LogError(ex, "Order {OrderId} could not be saved", orderId);
                throw;
            }
            """),
        new(FrameworkHints.Microsoft, QualityTopic.Levels,
            """logger.LogInformation("Payment {PaymentId} failed", paymentId);""",
            """logger.LogError("Payment {PaymentId} failed: {Reason}", paymentId, reason);"""),
        new(FrameworkHints.Microsoft, QualityTopic.SensitiveData,
            """logger.LogInformation("Sign-in: {Email} {Password}", email, password);""",
            """logger.LogInformation("Sign-in of user {UserId}", user.Id);"""),
        new(FrameworkHints.Microsoft, QualityTopic.Volume,
            """foreach (var row in rows) { logger.LogInformation("Row {Row} imported", row.Id); }""",
            """
            foreach (var row in rows) { logger.LogDebug("Row {Row} imported", row.Id); }
            logger.LogInformation("{Count} rows imported", rows.Count);
            """),
        new(FrameworkHints.Microsoft, QualityTopic.Context,
            """logger.LogInformation("Done, took {Time}", watch.Elapsed);""",
            """
            logger.LogInformation("Report {ReportId} created in {DurationMs} ms",
                report.Id, watch.ElapsedMilliseconds);
            """),
        new(FrameworkHints.Microsoft, QualityTopic.Outcome,
            """
            logger.LogInformation("Import {ImportId} started", id);
            await ImportAsync(id);
            """,
            """
            logger.LogInformation("Import {ImportId} started", id);
            try
            {
                await ImportAsync(id);
                logger.LogInformation("Import {ImportId} completed in {DurationMs} ms", id, watch.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Import {ImportId} failed after {DurationMs} ms", id, watch.ElapsedMilliseconds);
                throw;
            }
            """),

        // Serilog
        new(FrameworkHints.Serilog, QualityTopic.Time,
            """.WriteTo.Console(outputTemplate: "{Timestamp:HH:mm:ss} {Message}{NewLine}")""",
            """
            // Serilog.Formatting.Compact writes "@t" as UTC in the ISO 8601 format.
            .WriteTo.Console(new CompactJsonFormatter())
            """),
        new(FrameworkHints.Serilog, QualityTopic.StructuredValues,
            """Log.Information($"Order {orderId} completed");""",
            """Log.Information("Order {OrderId} completed", orderId);"""),
        new(FrameworkHints.Serilog, QualityTopic.Correlation,
            """Log.Information("Payment accepted");""",
            """
            // Configuration: .Enrich.FromLogContext()
            using (LogContext.PushProperty("CorrelationId", correlationId))
            {
                Log.Information("Payment {PaymentId} accepted", paymentId);
            }
            """),
        new(FrameworkHints.Serilog, QualityTopic.Exceptions,
            """catch (Exception ex) { Log.Error("Error: " + ex.Message); }""",
            """
            catch (Exception ex)
            {
                Log.Error(ex, "Order {OrderId} could not be saved", orderId);
                throw;
            }
            """),
        new(FrameworkHints.Serilog, QualityTopic.Levels,
            """Log.Information("Payment {PaymentId} failed", paymentId);""",
            """Log.Error("Payment {PaymentId} failed: {Reason}", paymentId, reason);"""),
        new(FrameworkHints.Serilog, QualityTopic.SensitiveData,
            """Log.Information("Sign-in {@Request}", request);""",
            """
            // Configuration: only what is needed leaves the object.
            .Destructure.ByTransforming<SignInRequest>(r => new { r.UserId })
            """),
        new(FrameworkHints.Serilog, QualityTopic.Volume,
            """.MinimumLevel.Debug()""",
            """
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
            .Filter.ByExcluding(Matching.WithProperty<string>("RequestPath", p => p.StartsWith("/health")))
            """),
        new(FrameworkHints.Serilog, QualityTopic.Context,
            """Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateLogger();""",
            """
            Log.Logger = new LoggerConfiguration()
                .Enrich.WithProperty("service.name", "orders")
                .Enrich.WithProperty("service.version", version)
                .Enrich.WithProperty("deployment.environment.name", environment)
                .WriteTo.Console(new CompactJsonFormatter())
                .CreateLogger();
            """),
        new(FrameworkHints.Serilog, QualityTopic.Outcome,
            """Log.Information("Import {ImportId} started", id);""",
            """
            Log.Information("Import {ImportId} {Outcome} in {DurationMs} ms",
                id, succeeded ? "completed" : "failed", watch.ElapsedMilliseconds);
            """),

        // NLog
        new(FrameworkHints.NLog, QualityTopic.Time,
            """<target name="file" xsi:type="File" layout="${time} ${message}" />""",
            """
            <layout xsi:type="JsonLayout" includeEventProperties="true">
              <attribute name="time" layout="${date:universalTime=true:format=o}" />
              <attribute name="level" layout="${level}" />
              <attribute name="message" layout="${message}" />
            </layout>
            """),
        new(FrameworkHints.NLog, QualityTopic.StructuredValues,
            """logger.Info($"Order {orderId} completed");""",
            """
            // Layout: <layout xsi:type="JsonLayout" includeEventProperties="true">
            logger.Info("Order {OrderId} completed", orderId);
            """),
        new(FrameworkHints.NLog, QualityTopic.Correlation,
            """logger.Info("Payment accepted");""",
            """
            // Layout: <layout xsi:type="JsonLayout" includeScopeProperties="true">
            using (ScopeContext.PushProperty("CorrelationId", correlationId))
            {
                logger.Info("Payment {PaymentId} accepted", paymentId);
            }
            """),
        new(FrameworkHints.NLog, QualityTopic.Exceptions,
            """catch (Exception ex) { logger.Error(ex.Message); }""",
            """
            catch (Exception ex)
            {
                // Layout: <attribute name="exception" layout="${exception:format=toString}" />
                logger.Error(ex, "Order {OrderId} could not be saved", orderId);
                throw;
            }
            """),
        new(FrameworkHints.NLog, QualityTopic.Levels,
            """logger.Info("Payment {PaymentId} failed", paymentId);""",
            """logger.Error("Payment {PaymentId} failed: {Reason}", paymentId, reason);"""),
        new(FrameworkHints.NLog, QualityTopic.SensitiveData,
            """logger.Info("Sign-in {@Request}", request);""",
            """
            LogManager.Setup().SetupSerialization(s =>
                s.RegisterObjectTransformation<SignInRequest>(r => new { r.UserId }));
            """),
        new(FrameworkHints.NLog, QualityTopic.Volume,
            """<logger name="*" minlevel="Trace" writeTo="file" />""",
            """
            <logger name="Microsoft.AspNetCore.*" maxlevel="Info" final="true" />
            <logger name="*" minlevel="Info" writeTo="file" />
            """),
        new(FrameworkHints.NLog, QualityTopic.Context,
            """<attribute name="message" layout="${message}" />""",
            """
            <attribute name="message" layout="${message}" />
            <attribute name="service" layout="orders" />
            <attribute name="version" layout="${assembly-version}" />
            <attribute name="host" layout="${machinename}" />
            """),
        new(FrameworkHints.NLog, QualityTopic.Outcome,
            """logger.Info("Import {ImportId} started", id);""",
            """
            logger.Info("Import {ImportId} {Outcome} in {DurationMs} ms",
                id, succeeded ? "completed" : "failed", watch.ElapsedMilliseconds);
            """),

        // Java
        new(FrameworkHints.Java, QualityTopic.Time,
            """<pattern>%d{HH:mm:ss} %-5level %logger - %msg%n</pattern>""",
            """<pattern>%d{yyyy-MM-dd'T'HH:mm:ss.SSSXXX, UTC} %-5level %logger - %msg%n</pattern>"""),
        new(FrameworkHints.Java, QualityTopic.StructuredValues,
            """log.info("Order " + orderId + " completed");""",
            """
            // SLF4J 2, with an encoder that writes JSON
            log.atInfo().addKeyValue("orderId", orderId).log("Order completed");
            """),
        new(FrameworkHints.Java, QualityTopic.Correlation,
            """log.info("Payment accepted");""",
            """
            try (var ignored = MDC.putCloseable("correlationId", correlationId)) {
                log.info("Payment {} accepted", paymentId);
            }
            """),
        new(FrameworkHints.Java, QualityTopic.Exceptions,
            """catch (IOException e) { log.error("Error: " + e.getMessage()); }""",
            """
            catch (IOException e) {
                // The exception is the last argument and has no placeholder.
                log.error("Order {} could not be saved", orderId, e);
                throw e;
            }
            """),
        new(FrameworkHints.Java, QualityTopic.Levels,
            """log.info("Payment {} failed", paymentId);""",
            """log.error("Payment {} failed: {}", paymentId, reason);"""),
        new(FrameworkHints.Java, QualityTopic.SensitiveData,
            """log.info("Sign-in {}", request);""",
            """log.info("Sign-in of user {}", request.getUserId());"""),
        new(FrameworkHints.Java, QualityTopic.Volume,
            """<root level="DEBUG">""",
            """
            <!-- logback.xml: at most five repetitions of the same message -->
            <turboFilter class="ch.qos.logback.classic.turbo.DuplicateMessageFilter">
              <AllowedRepetitions>5</AllowedRepetitions>
            </turboFilter>
            <root level="INFO">
            """),
        new(FrameworkHints.Java, QualityTopic.Context,
            """<encoder class="net.logstash.logback.encoder.LogstashEncoder" />""",
            """
            <encoder class="net.logstash.logback.encoder.LogstashEncoder">
              <customFields>{"service":"orders","version":"${APP_VERSION}"}</customFields>
            </encoder>
            """),
        new(FrameworkHints.Java, QualityTopic.Outcome,
            """log.info("Import {} started", id);""",
            """
            log.atInfo().addKeyValue("importId", id).addKeyValue("outcome", "completed")
                .addKeyValue("durationMs", durationMs).log("Import completed");
            """),

        // Python
        new(FrameworkHints.Python, QualityTopic.Time,
            """logging.basicConfig(format="%(asctime)s %(message)s", datefmt="%H:%M:%S")""",
            """
            class UtcFormatter(logging.Formatter):
                def formatTime(self, record, datefmt=None):
                    time = datetime.fromtimestamp(record.created, timezone.utc)
                    return time.isoformat(timespec="milliseconds")
            """),
        new(FrameworkHints.Python, QualityTopic.StructuredValues,
            """logger.info(f"Order {order_id} completed")""",
            """
            # with a formatter that writes JSON
            logger.info("Order completed", extra={"order_id": order_id})
            """),
        new(FrameworkHints.Python, QualityTopic.Correlation,
            """logger.info("Payment accepted")""",
            """
            correlation_id = contextvars.ContextVar("correlation_id", default=None)

            class CorrelationFilter(logging.Filter):
                def filter(self, record):
                    record.correlation_id = correlation_id.get()
                    return True
            """),
        new(FrameworkHints.Python, QualityTopic.Exceptions,
            """
            except OSError as error:
                logger.error(str(error))
            """,
            """
            except OSError:
                # adds the type, the message and the stack trace
                logger.exception("Order could not be saved", extra={"order_id": order_id})
                raise
            """),
        new(FrameworkHints.Python, QualityTopic.Levels,
            """logger.info("Payment failed")""",
            """logger.error("Payment failed", extra={"payment_id": payment_id, "reason": reason})"""),
        new(FrameworkHints.Python, QualityTopic.SensitiveData,
            """logger.info("Sign-in %s", request.json())""",
            """logger.info("Sign-in", extra={"user_id": user.id})"""),
        new(FrameworkHints.Python, QualityTopic.Volume,
            """
            for row in rows:
                logger.info("Row %s imported", row.id)
            """,
            """
            for row in rows:
                logger.debug("Row %s imported", row.id)
            logger.info("Rows imported", extra={"count": len(rows)})
            """),
        new(FrameworkHints.Python, QualityTopic.Context,
            """logger = logging.getLogger(__name__)""",
            """
            logger = logging.LoggerAdapter(
                logging.getLogger(__name__),
                {"service": "orders", "version": VERSION, "environment": ENVIRONMENT})
            """),
        new(FrameworkHints.Python, QualityTopic.Outcome,
            """
            logger.info("Import started")
            run_import(import_id)
            """,
            """
            logger.info("Import started", extra={"import_id": import_id})
            try:
                run_import(import_id)
            except Exception:
                logger.exception("Import failed", extra={"import_id": import_id})
                raise
            logger.info("Import completed", extra={"import_id": import_id, "duration_ms": duration_ms})
            """),

        // OpenTelemetry: records and settings of the collector, because the SDKs differ by language
        new(FrameworkHints.OpenTelemetry, QualityTopic.Time,
            """
            operators:
              - type: json_parser
            """,
            """
            # OpenTelemetry Collector, filelog receiver
            operators:
              - type: json_parser
                timestamp:
                  parse_from: attributes.time
                  layout: '%Y-%m-%dT%H:%M:%S.%L%z'
            """),
        new(FrameworkHints.OpenTelemetry, QualityTopic.StructuredValues,
            """{ "body": "Order 4711 completed" }""",
            """{ "body": "Order completed", "attributes": { "order.id": "4711" } }"""),
        new(FrameworkHints.OpenTelemetry, QualityTopic.Correlation,
            """{ "body": "Payment accepted" }""",
            """
            {
              "body": "Payment accepted",
              "trace_id": "4bf92f3577b34da6a3ce929d0e0e4736",
              "span_id": "00f067aa0ba902b7",
              "trace_flags": "01"
            }
            """),
        new(FrameworkHints.OpenTelemetry, QualityTopic.Exceptions,
            """{ "severity_text": "ERROR", "body": "Connection refused" }""",
            """
            {
              "severity_text": "ERROR",
              "body": "Order could not be saved",
              "attributes": {
                "exception.type": "java.net.ConnectException",
                "exception.message": "Connection refused",
                "exception.stacktrace": "java.net.ConnectException: Connection refused\n\tat ..."
              }
            }
            """),
        new(FrameworkHints.OpenTelemetry, QualityTopic.Levels,
            """{ "severity_text": "problem", "body": "Payment failed" }""",
            """{ "severity_text": "ERROR", "severity_number": 17, "body": "Payment failed" }"""),
        new(FrameworkHints.OpenTelemetry, QualityTopic.SensitiveData,
            """{ "attributes": { "user.email": "person@example.com" } }""",
            """
            # OpenTelemetry Collector. Better still: do not write the value at all.
            processors:
              attributes/private:
                actions:
                  - key: user.email
                    action: delete
            """),
        new(FrameworkHints.OpenTelemetry, QualityTopic.Volume,
            """processors: [batch]""",
            """
            # OpenTelemetry Collector
            processors:
              filter/health:
                logs:
                  log_record:
                    - 'attributes["url.path"] == "/health"'
            """),
        new(FrameworkHints.OpenTelemetry, QualityTopic.Context,
            """OTEL_SERVICE_NAME=unknown_service""",
            """
            OTEL_SERVICE_NAME=orders
            OTEL_RESOURCE_ATTRIBUTES=service.version=1.4.2,deployment.environment.name=production
            """),
        new(FrameworkHints.OpenTelemetry, QualityTopic.Outcome,
            """{ "body": "Import started", "attributes": { "import.id": "42" } }""",
            """
            {
              "body": "Import completed",
              "attributes": { "import.id": "42", "import.outcome": "completed", "import.duration_ms": 1830 }
            }
            """),
    ];

    /// <summary>Examples of a topic. Those of the libraries that the logs point to come first.</summary>
    public static IReadOnlyList<CodeExample> For(QualityTopic topic, IReadOnlyList<string> frameworks) =>
        Examples.Where(e => e.Topic == topic).OrderBy(e => frameworks.Contains(e.Framework) ? 0 : 1).ToList();
}
