using System.Net;
using System.Net.Http.Headers;
using System.Text;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Sources;
using LogDetective.Domain.Sources;

namespace LogDetective.Infrastructure.Remote;

/// <summary>Setting keys shared by HTTP-based connectors (Loki, Elasticsearch).</summary>
public static class HttpSourceSettings
{
    public const string BaseUrl = "baseUrl";
    public const string AuthMode = "authMode";
    public const string Username = "username";
    public const string Secret = "secret";
    public const string Headers = "headers";
    public const string TimeoutSeconds = "timeoutSeconds";
    public const string AllowInvalidCertificate = "allowInvalidCertificate";

    public const string AuthNone = "none";
    public const string AuthBasic = "basic";
    public const string AuthBearer = "bearer";
    public const string AuthApiKey = "apikey";

    public static IEnumerable<SettingDescriptor> Connection(string urlPlaceholder, bool includeApiKey)
    {
        yield return new SettingDescriptor
        {
            Key = BaseUrl, Label = "URL", Required = true, Placeholder = urlPlaceholder, Group = "Connection",
            Help = "HTTPS is recommended. Credentials are never sent over plain HTTP to another computer.",
        };

        var modes = new List<SettingOption>
        {
            new(AuthNone, "No authentication"),
            new(AuthBasic, "Basic (user name and password)"),
            new(AuthBearer, "Bearer token"),
        };
        if (includeApiKey)
        {
            modes.Add(new SettingOption(AuthApiKey, "API key"));
        }

        yield return new SettingDescriptor { Key = AuthMode, Label = "Authentication", Kind = SettingKind.Choice, DefaultValue = AuthNone, Options = modes };
        yield return new SettingDescriptor { Key = Username, Label = "User name", VisibleWhen = $"{AuthMode}={AuthBasic}" };
        yield return new SettingDescriptor
        {
            Key = Secret, Label = "Password / token / key", Kind = SettingKind.Secret,
            VisibleWhen = $"{AuthMode}={AuthBasic}|{AuthBearer}|{AuthApiKey}",
            Help = "Stored encrypted with Windows DPAPI for your user account. Never written to workspace exports.",
        };
        yield return new SettingDescriptor
        {
            Key = Headers, Label = "Extra headers", Kind = SettingKind.MultilineText, Placeholder = "Header-Name: value",
            Help = "One header per line. Do not put secrets here: headers are stored as plain configuration.",
        };
        yield return new SettingDescriptor { Key = TimeoutSeconds, Label = "Request timeout (seconds)", Kind = SettingKind.Number, DefaultValue = "60" };
        yield return new SettingDescriptor
        {
            Key = AllowInvalidCertificate, Label = "Accept invalid TLS certificates", Kind = SettingKind.Boolean, DefaultValue = "false",
            Help = "Only for test systems with self-signed certificates. Never enabled automatically.",
        };
    }

    public static void Validate(LogSourceConfiguration configuration, List<string> errors)
    {
        var url = configuration.Get(BaseUrl);
        if (url is null)
        {
            errors.Add("The URL is required.");
            return;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            errors.Add($"'{url}' is not a valid http(s) URL.");
            return;
        }

        var mode = configuration.Get(AuthMode) ?? AuthNone;
        if (mode != AuthNone && uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback)
        {
            errors.Add("Credentials would be sent unencrypted. Use an https:// URL, or no authentication.");
        }

        if (mode == AuthBasic && configuration.Get(Username) is null)
        {
            errors.Add("A user name is required for basic authentication.");
        }

        if (mode != AuthNone && configuration.CredentialReference is null)
        {
            errors.Add("The password, token or key has not been entered.");
        }

        foreach (var line in SplitLines(configuration.Get(Headers)))
        {
            if (line.IndexOf(':') <= 0)
            {
                errors.Add($"Header '{line}' must have the form 'Name: value'.");
            }
        }
    }

    internal static IEnumerable<string> SplitLines(string? text) =>
        (text ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>Supplies HTTP handlers. Replaced in tests by a stub handler.</summary>
public interface IHttpHandlerProvider
{
    HttpMessageHandler Get(bool allowInvalidCertificate);
}

public sealed class DefaultHttpHandlerProvider : IHttpHandlerProvider, IDisposable
{
    private readonly SocketsHttpHandler _secure = Create(false);
    private readonly Lazy<SocketsHttpHandler> _insecure = new(() => Create(true));

    public HttpMessageHandler Get(bool allowInvalidCertificate) => allowInvalidCertificate ? _insecure.Value : _secure;

    public void Dispose()
    {
        _secure.Dispose();
        if (_insecure.IsValueCreated)
        {
            _insecure.Value.Dispose();
        }
    }

    private static SocketsHttpHandler Create(bool allowInvalidCertificate)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            // A redirect could carry the query and custom headers, which can hold keys, to another server.
            AllowAutoRedirect = false,
        };
        if (allowInvalidCertificate)
        {
            // Explicit per-source opt-in only (section 21.2).
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        }

        return handler;
    }
}

/// <summary>An HTTP endpoint of one source with its authentication applied. Secrets stay in memory only.</summary>
internal sealed class HttpSourceClient : IDisposable
{
    private readonly HttpClient _client;
    private readonly AuthenticationHeaderValue? _authorization;
    private readonly List<(string Name, string Value)> _headers;
    private readonly string _sourceKind;

    private HttpSourceClient(HttpClient client, Uri baseUri, AuthenticationHeaderValue? authorization, List<(string, string)> headers, TimeSpan timeout, string sourceKind)
    {
        _client = client;
        BaseUri = baseUri;
        _authorization = authorization;
        _headers = headers;
        Timeout = timeout;
        _sourceKind = sourceKind;
    }

    public Uri BaseUri { get; }

    public TimeSpan Timeout { get; }

    public AuthenticationHeaderValue? Authorization => _authorization;

    public IReadOnlyList<(string Name, string Value)> Headers => _headers;

    public static async Task<HttpSourceClient> CreateAsync(
        LogSourceConfiguration configuration,
        ISecretStore secrets,
        IHttpHandlerProvider handlers,
        string sourceKind,
        IEnumerable<(string Name, string Value)>? extraHeaders,
        CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        HttpSourceSettings.Validate(configuration, errors);
        if (errors.Count > 0)
        {
            throw new LogSourceException(SourceErrorCategory.Configuration, string.Join(" ", errors));
        }

        var baseUrl = configuration.Get(HttpSourceSettings.BaseUrl)!.TrimEnd('/') + "/";
        var mode = configuration.Get(HttpSourceSettings.AuthMode) ?? HttpSourceSettings.AuthNone;
        string? secret = null;
        if (mode != HttpSourceSettings.AuthNone)
        {
            secret = await secrets.GetAsync(configuration.CredentialReference!, cancellationToken)
                     ?? throw new LogSourceException(SourceErrorCategory.Authentication,
                         "The stored password, token or key could not be found. Enter it again in the source settings.");
        }

        var authorization = mode switch
        {
            HttpSourceSettings.AuthBasic => new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{configuration.Get(HttpSourceSettings.Username)}:{secret}"))),
            HttpSourceSettings.AuthBearer => new AuthenticationHeaderValue("Bearer", secret),
            HttpSourceSettings.AuthApiKey => new AuthenticationHeaderValue("ApiKey", secret),
            _ => null,
        };

        var headers = HttpSourceSettings.SplitLines(configuration.Get(HttpSourceSettings.Headers))
            .Select(line => (line[..line.IndexOf(':')].Trim(), line[(line.IndexOf(':') + 1)..].Trim()))
            .ToList();
        if (extraHeaders is not null)
        {
            headers.AddRange(extraHeaders);
        }

        var timeout = TimeSpan.FromSeconds(Math.Clamp(configuration.GetInt(HttpSourceSettings.TimeoutSeconds, 60), 1, 3600));
        var handler = handlers.Get(configuration.GetBool(HttpSourceSettings.AllowInvalidCertificate));
        var client = new HttpClient(handler, disposeHandler: false) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        return new HttpSourceClient(client, new Uri(baseUrl), authorization, headers, timeout, sourceKind);
    }

    /// <summary>Sends a request and returns the successful response. Errors are classified (section 20.1).</summary>
    public async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string relativeUrl,
        HttpContent? content,
        CancellationToken cancellationToken,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead,
        bool allowNotFound = false)
    {
        using var request = new HttpRequestMessage(method, new Uri(BaseUri, relativeUrl)) { Content = content };
        request.Headers.Authorization = _authorization;
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        foreach (var (name, value) in _headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(request, completion, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LogSourceException(SourceErrorCategory.Timeout,
                $"{_sourceKind} did not answer within {Timeout.TotalSeconds:N0} seconds.", isRetryable: true);
        }
        catch (HttpRequestException ex)
        {
            throw new LogSourceException(SourceErrorCategory.Connection,
                $"Could not connect to {_sourceKind} at {BaseUri.GetLeftPart(UriPartial.Authority)}: {ex.Message}", isRetryable: true, ex);
        }

        if (response.IsSuccessStatusCode || (allowNotFound && response.StatusCode == HttpStatusCode.NotFound))
        {
            return response;
        }

        using (response)
        {
            var body = await ReadErrorAsync(response, cancellationToken);
            var (category, retryable, hint) = response.StatusCode switch
            {
                >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest => (SourceErrorCategory.Configuration, false,
                    $"The server redirects to {response.Headers.Location?.ToString() ?? "another address"}. Redirects are not followed; enter the final address if you trust it."),
                HttpStatusCode.Unauthorized => (SourceErrorCategory.Authentication, false, "Check the credentials."),
                HttpStatusCode.Forbidden => (SourceErrorCategory.Authorization, false, "The account is not allowed to read this data."),
                HttpStatusCode.NotFound => (SourceErrorCategory.Configuration, false, "Check the URL, index or tenant."),
                HttpStatusCode.TooManyRequests => (SourceErrorCategory.RateLimit, true, "The server is limiting requests; try again later."),
                HttpStatusCode.BadRequest => (SourceErrorCategory.QuerySyntax, false, "The server rejected the query."),
                HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => (SourceErrorCategory.Timeout, true, "Narrow the time range."),
                >= HttpStatusCode.InternalServerError => (SourceErrorCategory.SourceUnavailable, true, "The server reported an internal error."),
                _ => (SourceErrorCategory.Unknown, false, string.Empty),
            };
            throw new LogSourceException(category,
                $"{_sourceKind} returned {(int)response.StatusCode} {response.ReasonPhrase}. {hint} {body}".Trim(), retryable);
        }
    }

    public void Dispose() => _client.Dispose();

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            text = text.ReplaceLineEndings(" ").Trim();
            return SensitiveDataDetector.Mask(text.Length > 500 ? text[..500] + "…" : text);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            return string.Empty;
        }
    }
}
