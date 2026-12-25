using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Diffra.Connect;

/// <summary>A request a service refused, or that never reached it. The message never holds a credential.</summary>
public sealed class ApiException(string message, HttpStatusCode? status = null) : Exception(message)
{
    /// <summary>The service's answer, or null when there was none.</summary>
    public HttpStatusCode? Status { get; } = status;

    /// <summary>The credential may not do this, as on a pull request from a fork.</summary>
    public bool Refused => Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
}

/// <summary>
/// One service's API. It sends credentials to that address only: a redirect is an error, and an address that is not
/// HTTPS is refused unless it is this machine.
/// </summary>
public sealed class Api
{
    private const int Attempts = 4;
    private const int MaximumResponse = 64 * 1024 * 1024;
    private readonly HttpClient client;
    private readonly Uri root;
    private readonly IReadOnlyList<KeyValuePair<string, string>> headers;

    /// <param name="address">Where paths start, such as <c>https://api.github.com</c>.</param>
    public Api(HttpClient client, string address, params IReadOnlyList<KeyValuePair<string, string>> headers)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(address);
        if (!Uri.TryCreate(address.TrimEnd('/') + "/", UriKind.Absolute, out var uri) || (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)))
        {
            throw new ApiException($"'{Without(address)}' is not an HTTPS address.");
        }

        this.client = client;
        root = uri;
        this.headers = headers;
    }

    /// <summary>How JSON bodies are written.</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Waits between attempts. Tests replace it.</summary>
    public Func<TimeSpan, Task> Wait { get; init; } = Task.Delay;

    /// <summary>The client every command uses.</summary>
    public static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("diffra-connect", "1"));
        return client;
    }

    public static KeyValuePair<string, string> Header(string name, string value) => new(name, value);

    public static KeyValuePair<string, string> Bearer(string token) => new("Authorization", "Bearer " + token);

    /// <summary>The value of an Authorization header with a user name and password.</summary>
    public static string BasicValue(string user, string password) => "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}"));

    public Task<JsonElement> Get(string path) => Send(HttpMethod.Get, path, null);

    public Task<JsonElement> Post(string path, object body) => Send(HttpMethod.Post, path, Body(body));

    public Task<JsonElement> Put(string path, object body) => Send(HttpMethod.Put, path, Body(body));

    public Task<JsonElement> Patch(string path, object body) => Send(HttpMethod.Patch, path, Body(body));

    /// <summary>Sends a request, trying again when the service is busy, and reads its JSON answer, if any.</summary>
    public async Task<JsonElement> Send(HttpMethod method, string path, Func<HttpContent>? body)
    {
        var bytes = await SendBytes(method, path, body).ConfigureAwait(false);
        if (bytes.Length == 0)
        {
            return default;
        }

        try
        {
            using var document = JsonDocument.Parse(bytes);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Several services answer a post with plain text, such as "ok".
            return default;
        }
    }

    public async Task<byte[]> SendBytes(HttpMethod method, string path, Func<HttpContent>? body)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(path);
        var address = path.Length == 0 ? new Uri(root.AbsoluteUri.TrimEnd('/')) : new Uri(root, path.TrimStart('/'));
        if (address.Host != root.Host || address.Scheme != root.Scheme || address.Port != root.Port)
        {
            throw new ApiException($"'{address.Host}' is not the address the credential is for.");
        }

        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, address) { Content = body?.Invoke() };
            foreach (var (name, value) in headers)
            {
                if (!request.Headers.TryAddWithoutValidation(name, value))
                {
                    request.Content?.Headers.TryAddWithoutValidation(name, value);
                }
            }

            string problem;
            HttpStatusCode? status = null;
            TimeSpan? asked = null;
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                if (response.Content.Headers.ContentLength > MaximumResponse)
                {
                    throw new ApiException($"{method} {address.Host} answered with more than {MaximumResponse} bytes.");
                }

                var answer = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    return answer;
                }

                status = response.StatusCode;
                asked = response.Headers.RetryAfter?.Delta;
                problem = $"{(int)status} {response.ReasonPhrase}{Message(answer)}";
                if (status is not (HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout) || asked > TimeSpan.FromMinutes(1))
                {
                    throw new ApiException($"{method} {address.Host}{Shown(address)}: {problem}", status);
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException)
            {
                problem = exception is TaskCanceledException ? "no answer in time" : exception.Message;
            }

            if (attempt == Attempts)
            {
                throw new ApiException($"{method} {address.Host}{Shown(address)}: {problem}, after {Attempts} attempts", status);
            }

            await Wait(asked ?? TimeSpan.FromSeconds(Math.Pow(2, attempt - 1))).ConfigureAwait(false);
        }
    }

    /// <summary>Reads every page of a list that takes <c>per_page</c> and <c>page</c>, up to a limit.</summary>
    public async Task<IReadOnlyList<JsonElement>> Pages(string path, string? member = null, int maximum = 1000)
    {
        ArgumentNullException.ThrowIfNull(path);
        var items = new List<JsonElement>();
        for (var page = 1; items.Count < maximum; page++)
        {
            var answer = await Get($"{path}{(path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}per_page=100&page={page.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
            var list = member is null ? answer : answer.GetProperty(member);
            items.AddRange(list.EnumerateArray());
            if (list.GetArrayLength() < 100)
            {
                break;
            }
        }

        return items;
    }

    public static Func<HttpContent> Body(object body) => () => new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");

    // A webhook's path is its secret, so only the paths of real APIs are shown.
    private string Shown(Uri address) => headers.Count == 0 ? string.Empty : address.AbsolutePath;

    private static string Without(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.Scheme + "://" + uri.Host : "the address";

    // The service's own reason, when it gives one in a usual place.
    private static string Message(byte[] answer)
    {
        try
        {
            using var document = JsonDocument.Parse(answer);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in new[] { "message", "error_description", "error", "errors", "description" })
                {
                    if (document.RootElement.TryGetProperty(name, out var value))
                    {
                        var text = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
                        return ": " + new string([.. text.Take(300).Select(character => char.IsControl(character) ? ' ' : character)]);
                    }
                }
            }
        }
        catch (JsonException)
        {
            // An HTML error page says nothing more than the status does.
        }

        return string.Empty;
    }
}
