using System.Net;
using Diffra.Testing;

namespace Diffra.Connect.Tests;

/// <summary>How requests are made: where credentials may go, when to try again, and what a message shows.</summary>
public static class ApiTests
{
    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("api")
            .Test("credentials go only to HTTPS and only to their own address", Addresses)
            .Test("a busy service is asked again and a refusal is not", Retries)
            .Test("messages hold the service's reason and never a credential or webhook path", Messages)
            .Test("lists are read page by page", Pages);
    }

    private static void Addresses()
    {
        using var service = new FakeService().On("GET /x", "{}");
        using var client = new HttpClient(service, false);
        Check.Throws<ApiException>(() => _ = new Api(client, "http://api.example.com", Api.Bearer("secret")));
        Check.Throws<ApiException>(() => _ = new Api(client, "file:///etc/passwd"));
        var api = new Api(client, "https://api.example.com/", Api.Bearer("secret"));
        Check.Throws<ApiException>(() => api.Get("https://evil.example/x").GetAwaiter().GetResult());
        Check.Throws<ApiException>(() => api.Get("https://api.example.com:444/x").GetAwaiter().GetResult());
        Check.Equal(0, service.Requests.Count);
        new Api(client, "http://127.0.0.1:9").Get("x").GetAwaiter().GetResult();
        Check.Equal(1, service.Requests.Count);
    }

    private static void Retries()
    {
        using var service = new FakeService().On("GET /busy", (503, ""), (429, ""), (200, "{\"a\":1}")).On("GET /down", (502, "")).On("GET /no", (403, "{\"message\":\"no\"}"));
        using var client = new HttpClient(service, false);
        var waits = new List<double>();
        var api = new Api(client, "https://x.example", Api.Bearer("t")) { Wait = time => { waits.Add(time.TotalSeconds); return Task.CompletedTask; } };
        Check.Equal(1, api.Get("busy").GetAwaiter().GetResult().GetProperty("a").GetInt32());
        Check.Equal("1 2", string.Join(' ', waits));
        Check.Contains("after 4 attempts", Check.Throws<ApiException>(() => api.Get("down").GetAwaiter().GetResult()).Message);
        service.Requests.Clear();
        Check.True(Check.Throws<ApiException>(() => api.Get("no").GetAwaiter().GetResult()).Refused, "refused");
        Check.Equal(1, service.Requests.Count);
    }

    private static void Messages()
    {
        using var service = new FakeService().On("POST /services/T0/SECRET", (400, "{\"error\":\"bad\\nthing\"}")).On("GET /a", (404, "<html>"));
        using var client = new HttpClient(service, false);
        var webhook = Check.Throws<ApiException>(() => new Api(client, "https://hooks.example/services/T0/SECRET").Post("", new { }).GetAwaiter().GetResult()).Message;
        Check.Equal("POST hooks.example: 400 Bad Request: bad thing", webhook);
        var message = Check.Throws<ApiException>(() => new Api(client, "https://x.example", Api.Bearer("SECRET")).Get("a").GetAwaiter().GetResult());
        Check.Equal("GET x.example/a: 404 Not Found", message.Message);
        Check.Equal(HttpStatusCode.NotFound, message.Status);
    }

    private static void Pages()
    {
        var full = $"[{string.Join(',', Enumerable.Range(0, 100))}]";
        using var service = new FakeService().On("GET /list", (200, full), (200, "[100,101]"));
        using var client = new HttpClient(service, false);
        Check.Equal(102, new Api(client, "https://x.example").Pages("list?a=1").GetAwaiter().GetResult().Count);
        Check.Equal("GET /list?a=1&per_page=100&page=2", service.Requests[1].ToString());
    }
}
