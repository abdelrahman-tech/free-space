using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FreeSpace.Web.Api;

namespace FreeSpace.Web.Tests.Support;

public sealed record ApiResponse(HttpStatusCode Status, HttpResponseHeaders Headers, HttpContentHeaders ContentHeaders, string Body)
{
    private static readonly JsonSerializerOptions Options = ApiJson.CreateOptions();

    public int Code => (int)Status;

    public JsonElement Json => JsonDocument.Parse(Body).RootElement.Clone();

    public string? Header(string name) => Headers.TryGetValues(name, out IEnumerable<string>? values) ? string.Join(",", values) : ContentHeaders.TryGetValues(name, out values) ? string.Join(",", values) : null;

    public T As<T>() => JsonSerializer.Deserialize<T>(Body, Options) ?? throw new InvalidOperationException("The response body was JSON null.");

    public IReadOnlyList<string> SetCookies => Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? values) ? values.ToList() : [];

    public bool IsProblem => ContentHeaders.ContentType?.MediaType == "application/problem+json";

    public string ProblemDetail => Json.GetProperty("detail").GetString() ?? string.Empty;
}

/// <summary>A browser stand-in: keeps cookies, and (by default) sends the anti-CSRF header the UI always sends.</summary>
public sealed class ApiClient : IDisposable
{
    public const string SessionCookieName = "fs_session";

    private static readonly JsonSerializerOptions Options = ApiJson.CreateOptions();
    private readonly CookieContainer _cookies = new();
    private readonly HttpClient _http;
    private readonly bool _sendCsrfHeader;

    public ApiClient(Uri baseAddress, bool sendCsrfHeader = true)
    {
        BaseAddress = baseAddress;
        _sendCsrfHeader = sendCsrfHeader;
        _http = new HttpClient(new SocketsHttpHandler { CookieContainer = _cookies, UseCookies = true, AllowAutoRedirect = false, ResponseDrainTimeout = TimeSpan.Zero })   // never drain an endless event stream on dispose
         { BaseAddress = baseAddress, Timeout = TimeSpan.FromSeconds(30) };
    }

    public Uri BaseAddress { get; }

    public string? SessionCookie => _cookies.GetCookies(BaseAddress)[SessionCookieName]?.Value;

    public void SetSessionCookie(string value) => _cookies.Add(BaseAddress, new Cookie(SessionCookieName, value, "/"));

    public void ClearCookies()
    {
        foreach (Cookie cookie in _cookies.GetCookies(BaseAddress)) cookie.Expired = true;
    }

    public Task<ApiResponse> GetAsync(string path, Action<HttpRequestMessage>? tweak = null) => SendAsync(HttpMethod.Get, path, null, tweak);

    public Task<ApiResponse> PostAsync(string path, object? body = null, Action<HttpRequestMessage>? tweak = null) => SendAsync(HttpMethod.Post, path, body, tweak);

    public Task<ApiResponse> PutAsync(string path, object? body = null, Action<HttpRequestMessage>? tweak = null) => SendAsync(HttpMethod.Put, path, body, tweak);

    public Task<ApiResponse> DeleteAsync(string path, Action<HttpRequestMessage>? tweak = null) => SendAsync(HttpMethod.Delete, path, null, tweak);

    public Task<ApiResponse> LoginAsync(string username, string password) => PostAsync("/api/auth/login", new LoginRequest(username, password));

    /// <summary>Sends a raw JSON text (or any content) so tests can submit malformed or hand-written bodies.</summary>
    public Task<ApiResponse> PostRawAsync(string path, string rawBody, string contentType = "application/json")
        => SendAsync(HttpMethod.Post, path, null, request => request.Content = new StringContent(rawBody, Encoding.UTF8, contentType));

    public async Task<ApiResponse> SendAsync(HttpMethod method, string path, object? body = null, Action<HttpRequestMessage>? tweak = null)
    {
        using HttpRequestMessage request = new(method, path);
        if (_sendCsrfHeader) request.Headers.Add("X-Requested-With", "FreeSpace");
        if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body, Options), Encoding.UTF8, "application/json");
        tweak?.Invoke(request);
        using HttpResponseMessage response = await _http.SendAsync(request);
        return new ApiResponse(response.StatusCode, response.Headers, response.Content.Headers, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Opens a streaming GET (server-sent events) and returns once the headers have arrived.</summary>
    public async Task<HttpResponseMessage> OpenStreamAsync(string path, CancellationToken cancellationToken)
    {
        HttpRequestMessage request = new(HttpMethod.Get, path);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    public void Dispose() => _http.Dispose();
}
