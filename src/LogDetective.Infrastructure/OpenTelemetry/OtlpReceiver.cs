using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using LogDetective.Application.Common;
using LogDetective.Infrastructure.Files.Reading;

namespace LogDetective.Infrastructure.OpenTelemetry;

/// <summary>
/// Accepts OTLP over HTTP from programs on this computer while a live view is open. It listens on "localhost" only, so
/// nothing can be sent to it from the network, and refuses requests that a web page could make.
/// </summary>
internal sealed class OtlpReceiver : IDisposable
{
    private const int MaxBodyBytes = 16 * 1024 * 1024;
    private const string Protobuf = "application/x-protobuf";
    private const string Json = "application/json";

    private readonly HttpListener _listener = new();

    public OtlpReceiver(int port)
    {
        _listener.Prefixes.Add($"http://localhost:{port}/");
        try
        {
            _listener.Start();
        }
        catch (HttpListenerException ex)
        {
            throw new LogSourceException(SourceErrorCategory.Configuration, $"Port {port} cannot be used: {ex.Message} Another collector may be using it.", inner: ex);
        }
    }

    /// <summary>Handles requests until it is cancelled. <paramref name="receive"/> completes when the data has been taken over.</summary>
    public async Task RunAsync(Func<JsonDocument, Task> receive, CancellationToken cancellationToken)
    {
        await using var stop = cancellationToken.Register(_listener.Abort);
        while (true)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new LogSourceException(SourceErrorCategory.Connection, $"The receiver stopped: {ex.Message}", inner: ex);
            }

            try
            {
                await HandleAsync(context, receive, cancellationToken);
            }
            catch (Exception ex) when (ex is HttpListenerException or IOException)
            {
                // The sender has closed the connection; the next request is not affected.
            }
        }
    }

    private static async Task HandleAsync(HttpListenerContext context, Func<JsonDocument, Task> receive, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var type = request.ContentType?.Split(';')[0].Trim().ToLowerInvariant();
        var path = request.Url?.AbsolutePath.TrimEnd('/');
        var status = request switch
        {
            // Browsers always state the origin of a page that posts data.
            _ when request.Headers["Origin"] is not null || request.Headers["Sec-Fetch-Site"] is not null => HttpStatusCode.Forbidden,
            _ when path is not ("/v1/logs" or "/v1/traces") => HttpStatusCode.NotFound,
            _ when request.HttpMethod != "POST" => HttpStatusCode.MethodNotAllowed,
            _ when type is not (Protobuf or Json) => HttpStatusCode.UnsupportedMediaType,
            _ => HttpStatusCode.OK,
        };
        if (status == HttpStatusCode.OK)
        {
            try
            {
                var body = await ReadBodyAsync(request, cancellationToken);
                using var document = type == Json ? JsonDocument.Parse(body) : ToDocument(path == "/v1/logs" ? OtlpProtobuf.ReadLogs(body.Span) : OtlpProtobuf.ReadTraces(body.Span));
                await receive(document);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                status = HttpStatusCode.BadRequest;
            }
        }

        context.Response.StatusCode = (int)status;
        context.Response.ContentType = type == Protobuf ? Protobuf : Json;
        if (type != Protobuf)
        {
            await context.Response.OutputStream.WriteAsync("{}"u8.ToArray(), cancellationToken);
        }

        context.Response.Close();
    }

    private static JsonDocument ToDocument(JsonObject message) => JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(message));

    private static async Task<ReadOnlyMemory<byte>> ReadBodyAsync(HttpListenerRequest request, CancellationToken cancellationToken)
    {
        Stream input = request.Headers["Content-Encoding"]?.ToLowerInvariant() switch
        {
            null or "" or "identity" => new DecompressionGuard(request.InputStream, MaxBodyBytes),
            "gzip" => new DecompressionGuard(new GZipStream(request.InputStream, CompressionMode.Decompress), MaxBodyBytes),
            _ => throw new InvalidDataException("Unknown content encoding."),
        };
        await using (input)
        {
            var body = new MemoryStream();
            await input.CopyToAsync(body, cancellationToken);
            return body.GetBuffer().AsMemory(0, (int)body.Length);
        }
    }

    public void Dispose() => _listener.Close();
}
