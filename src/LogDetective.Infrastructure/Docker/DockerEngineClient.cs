using System.Buffers.Binary;
using System.Globalization;
using System.IO.Pipes;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using LogDetective.Application.Common;

namespace LogDetective.Infrastructure.Docker;

public sealed record DockerContainer(
    string Id,
    string Name,
    string Image,
    string State,
    string Status,
    DateTimeOffset Created,
    IReadOnlyDictionary<string, string> Labels)
{
    public string ShortId => Id.Length > 12 ? Id[..12] : Id;
}

public enum DockerStream
{
    Stdout = 1,
    Stderr = 2,
}

public sealed record DockerLogLine(DockerStream Stream, DateTimeOffset? Timestamp, string Text);

/// <summary>
/// Minimal, read-only Docker Engine API client (FR-040..044, section 21.4). It only lists and inspects containers and
/// reads their logs: it has no method that could start, stop or execute anything.
/// </summary>
public sealed class DockerEngineClient : IDisposable
{
    public const string DefaultWindowsEndpoint = "npipe:////./pipe/docker_engine";
    public const string DefaultUnixEndpoint = "unix:///var/run/docker.sock";

    private readonly HttpClient _client;

    public DockerEngineClient(string endpoint, HttpMessageHandler? handler = null)
    {
        Endpoint = endpoint;
        if (handler is not null)
        {
            _client = new HttpClient(handler, disposeHandler: false) { BaseAddress = new Uri("http://docker/") };
        }
        else if (endpoint.StartsWith("npipe://", StringComparison.OrdinalIgnoreCase))
        {
            var pipeName = endpoint["npipe://".Length..].TrimStart('/').Split('/', 3) is { Length: 3 } parts && parts[1] == "pipe" ? parts[2] : "docker_engine";
            var server = endpoint["npipe://".Length..].TrimStart('/').Split('/')[0] is { Length: > 0 } s ? s : ".";
            var socketsHandler = new SocketsHttpHandler
            {
                ConnectCallback = async (_, ct) =>
                {
                    var pipe = new NamedPipeClientStream(server, pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                    await pipe.ConnectAsync(5000, ct);
                    return pipe;
                },
            };
            _client = new HttpClient(socketsHandler) { BaseAddress = new Uri("http://docker/") };
        }
        else if (endpoint.StartsWith("unix://", StringComparison.OrdinalIgnoreCase))
        {
            var path = endpoint["unix://".Length..];
            var socketsHandler = new SocketsHttpHandler
            {
                ConnectCallback = async (_, ct) =>
                {
                    var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
                    await socket.ConnectAsync(new System.Net.Sockets.UnixDomainSocketEndPoint(path), ct);
                    return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
                },
            };
            _client = new HttpClient(socketsHandler) { BaseAddress = new Uri("http://docker/") };
        }
        else
        {
            var url = endpoint.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase) ? "http://" + endpoint["tcp://".Length..] : endpoint;
            _client = new HttpClient { BaseAddress = new Uri(url.TrimEnd('/') + "/") };
        }

        _client.Timeout = Timeout.InfiniteTimeSpan;
    }

    public string Endpoint { get; }

    public static string? ValidateEndpoint(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return "The Docker endpoint is required.";
        }

        if (endpoint.StartsWith("npipe://", StringComparison.OrdinalIgnoreCase) || endpoint.StartsWith("unix://", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var url = endpoint.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase) ? "http://" + endpoint["tcp://".Length..] : endpoint;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp)
        {
            return "Use npipe:////./pipe/docker_engine, unix:///var/run/docker.sock or tcp://host:2375. TLS endpoints with client certificates are not supported yet.";
        }

        return uri.IsLoopback ? null : "A plain TCP Docker endpoint on another computer is unencrypted and unauthenticated. Only local endpoints are allowed.";
    }

    public async Task<string> GetVersionAsync(CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync("version", cancellationToken);
        var root = document.RootElement;
        return $"Docker {root.GetProperty("Version").GetString()} (API {root.GetProperty("ApiVersion").GetString()}, {root.GetProperty("Os").GetString()})";
    }

    public async Task<IReadOnlyList<DockerContainer>> ListContainersAsync(CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync("containers/json?all=1", cancellationToken);
        var containers = new List<DockerContainer>();
        foreach (var c in document.RootElement.EnumerateArray())
        {
            var names = c.TryGetProperty("Names", out var n) ? n.EnumerateArray().Select(x => x.GetString()!.TrimStart('/')).ToList() : [];
            var labels = new Dictionary<string, string>(StringComparer.Ordinal);
            if (c.TryGetProperty("Labels", out var l) && l.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in l.EnumerateObject())
                {
                    labels[p.Name] = p.Value.GetString() ?? string.Empty;
                }
            }

            containers.Add(new DockerContainer(
                c.GetProperty("Id").GetString()!,
                names.FirstOrDefault() ?? c.GetProperty("Id").GetString()![..12],
                c.TryGetProperty("Image", out var image) ? image.GetString() ?? string.Empty : string.Empty,
                c.TryGetProperty("State", out var state) ? state.GetString() ?? string.Empty : string.Empty,
                c.TryGetProperty("Status", out var status) ? status.GetString() ?? string.Empty : string.Empty,
                DateTimeOffset.FromUnixTimeSeconds(c.TryGetProperty("Created", out var created) ? created.GetInt64() : 0),
                labels));
        }

        return containers;
    }

    /// <summary>True when the container was started with a TTY: its log stream is then not multiplexed.</summary>
    public async Task<bool> HasTtyAsync(string container, CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync($"containers/{Uri.EscapeDataString(container)}/json", cancellationToken);
        return document.RootElement.GetProperty("Config").TryGetProperty("Tty", out var tty) && tty.GetBoolean();
    }

    public async IAsyncEnumerable<DockerLogLine> ReadLogsAsync(
        string container,
        bool stdout,
        bool stderr,
        DateTimeOffset? since,
        DateTimeOffset? until,
        int? tail,
        bool follow,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var tty = await HasTtyAsync(container, cancellationToken);
        var query = new StringBuilder($"containers/{Uri.EscapeDataString(container)}/logs?timestamps=1");
        query.Append(stdout ? "&stdout=1" : "&stdout=0").Append(stderr ? "&stderr=1" : "&stderr=0");
        if (since is { } s)
        {
            query.Append("&since=").Append(ToDockerTime(s));
        }

        if (until is { } u)
        {
            query.Append("&until=").Append(ToDockerTime(u));
        }

        if (tail is { } t)
        {
            query.Append("&tail=").Append(t.ToString(CultureInfo.InvariantCulture));
        }

        if (follow)
        {
            query.Append("&follow=1");
        }

        using var response = await SendAsync(query.ToString(), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await foreach (var line in ReadStreamAsync(stream, tty, cancellationToken))
        {
            yield return line;
        }
    }

    /// <summary>
    /// Splits a log stream into lines. Without a TTY the stream is multiplexed: frames of an 8-byte header
    /// (stream type, 3 zero bytes, big-endian payload length) followed by the payload.
    /// </summary>
    public static async IAsyncEnumerable<DockerLogLine> ReadStreamAsync(
        Stream stream,
        bool tty,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var pending = new Dictionary<DockerStream, StringBuilder>
        {
            [DockerStream.Stdout] = new(),
            [DockerStream.Stderr] = new(),
        };
        var decoder = new Dictionary<DockerStream, Decoder>
        {
            [DockerStream.Stdout] = Encoding.UTF8.GetDecoder(),
            [DockerStream.Stderr] = Encoding.UTF8.GetDecoder(),
        };
        var header = new byte[8];
        var buffer = new byte[16 * 1024];
        var chars = new char[Encoding.UTF8.GetMaxCharCount(buffer.Length)];

        while (true)
        {
            DockerStream kind;
            int length;
            if (tty)
            {
                kind = DockerStream.Stdout;
                length = await stream.ReadAsync(buffer, cancellationToken);
                if (length == 0)
                {
                    break;
                }

                foreach (var line in Append(kind, buffer, length))
                {
                    yield return line;
                }

                continue;
            }

            if (!await ReadExactlyAsync(stream, header, header.Length, cancellationToken))
            {
                break;
            }

            kind = header[0] == 2 ? DockerStream.Stderr : DockerStream.Stdout;
            var remaining = (int)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
            while (remaining > 0)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining)), cancellationToken);
                if (read == 0)
                {
                    remaining = 0;
                    break;
                }

                remaining -= read;
                foreach (var line in Append(kind, buffer, read))
                {
                    yield return line;
                }
            }
        }

        foreach (var (kind, text) in pending)
        {
            if (text.Length > 0)
            {
                yield return ParseLine(kind, text.ToString());
            }
        }

        IEnumerable<DockerLogLine> Append(DockerStream kind, byte[] bytes, int count)
        {
            var charCount = decoder[kind].GetChars(bytes, 0, count, chars, 0);
            var text = pending[kind];
            var lines = new List<DockerLogLine>();
            for (var i = 0; i < charCount; i++)
            {
                if (chars[i] == '\n')
                {
                    if (text.Length > 0 && text[^1] == '\r')
                    {
                        text.Length--;
                    }

                    lines.Add(ParseLine(kind, text.ToString()));
                    text.Clear();
                }
                else
                {
                    text.Append(chars[i]);
                }
            }

            return lines;
        }
    }

    /// <summary>Splits the RFC 3339 timestamp Docker prepends when <c>timestamps=1</c>.</summary>
    internal static DockerLogLine ParseLine(DockerStream kind, string line)
    {
        var space = line.IndexOf(' ');
        if (space > 19 && DateTimeOffset.TryParse(line.AsSpan(0, space), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ts))
        {
            return new DockerLogLine(kind, ts, line[(space + 1)..]);
        }

        return new DockerLogLine(kind, null, line);
    }

    public void Dispose() => _client.Dispose();

    private static string ToDockerTime(DateTimeOffset value)
    {
        var unix = value.ToUnixTimeMilliseconds();
        return (unix / 1000).ToString(CultureInfo.InvariantCulture) + "." + (unix % 1000).ToString("000", CultureInfo.InvariantCulture);
    }

    private static async Task<bool> ReadExactlyAsync(Stream stream, byte[] buffer, int count, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < count)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), cancellationToken);
            if (read == 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }

    private async Task<JsonDocument> GetJsonAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(path, HttpCompletionOption.ResponseContentRead, cancellationToken);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
    }

    private async Task<HttpResponseMessage> SendAsync(string path, HttpCompletionOption completion, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await _client.GetAsync(path, completion, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException && !cancellationToken.IsCancellationRequested)
        {
            throw new LogSourceException(SourceErrorCategory.Connection,
                $"Docker is not reachable at {Endpoint}. Make sure Docker Desktop or the Docker engine is running. ({ex.Message})",
                isRetryable: true, ex);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            string? message = null;
            try
            {
                using var doc = JsonDocument.Parse(body);
                message = doc.RootElement.TryGetProperty("message", out var m) ? m.GetString() : null;
            }
            catch (JsonException)
            {
            }

            throw response.StatusCode switch
            {
                HttpStatusCode.NotFound => new LogSourceException(SourceErrorCategory.Configuration, message ?? "Container not found."),
                HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => new LogSourceException(SourceErrorCategory.Authorization, message ?? "Access to Docker was denied."),
                _ => new LogSourceException(SourceErrorCategory.SourceUnavailable, $"Docker returned {(int)response.StatusCode}: {message ?? body}", isRetryable: true),
            };
        }
    }
}
