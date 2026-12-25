using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Diffra.Engine;
using Diffra.Protocol;
using Diffra.Reports;

namespace Diffra.Connect.Sinks;

/// <summary>
/// Object stores. The whole result folder goes under <c>repository/commit/workflow/</c>, so a report can be linked to
/// for longer than a CI host keeps an artifact.
/// </summary>
internal static class Storage
{
    public static IReadOnlyList<Sink> All { get; } =
    [
        new("s3", "Amazon S3, Cloudflare R2, MinIO and others like it", "S3_BUCKET AWS_REGION AWS_ACCESS_KEY_ID AWS_SECRET_ACCESS_KEY [AWS_SESSION_TOKEN] [S3_ENDPOINT] [S3_PREFIX]", AttentionLevel.Quiet, S3),
        new("gcs", "Google Cloud Storage", "GCS_BUCKET GOOGLE_ACCESS_TOKEN [GCS_PREFIX]", AttentionLevel.Quiet, Gcs),
        new("azure-blob", "Azure Blob Storage", "AZURE_BLOB_CONTAINER_URL AZURE_ACCESS_TOKEN [AZURE_BLOB_PREFIX]", AttentionLevel.Quiet, AzureBlob),
        new("diffra-server", "A Diffra server, with the record and the result", "DIFFRA_SERVER_URL [DIFFRA_SERVER_AUDIENCE] [DIFFRA_ID_TOKEN]", AttentionLevel.Quiet, Server),
    ];

    private static async Task<string?> S3(SinkCall call)
    {
        var bucket = call.Need("S3_BUCKET");

        // A given endpoint gets the bucket in the path, which every store like S3 understands.
        var root = call.Variables["S3_ENDPOINT"] is { } endpoint ? $"{endpoint.TrimEnd('/')}/{bucket}" : $"https://{bucket}.s3.{call.Need("AWS_REGION")}.amazonaws.com";
        foreach (var (name, type, body) in Files(call))
        {
            await Aws.Send(call, "s3", $"{root}/{Key(call, "S3_PREFIX", name)}", body, type, HttpMethod.Put).ConfigureAwait(false);
        }

        return $"s3://{bucket}/{Key(call, "S3_PREFIX", string.Empty)}";
    }

    private static async Task<string?> Gcs(SinkCall call)
    {
        var bucket = call.Need("GCS_BUCKET");
        var api = call.Api("https://storage.googleapis.com", Api.Bearer(call.Need("GOOGLE_ACCESS_TOKEN")));
        foreach (var (name, type, body) in Files(call))
        {
            await api.SendBytes(HttpMethod.Post, $"upload/storage/v1/b/{Uri.EscapeDataString(bucket)}/o?uploadType=media&name={Uri.EscapeDataString(Uri.UnescapeDataString(Key(call, "GCS_PREFIX", name)))}", Events.Bytes(body, type)).ConfigureAwait(false);
        }

        return $"gs://{bucket}/{Key(call, "GCS_PREFIX", string.Empty)}";
    }

    private static async Task<string?> AzureBlob(SinkCall call)
    {
        var container = call.Need("AZURE_BLOB_CONTAINER_URL").TrimEnd('/');
        var api = call.Api(container, Api.Bearer(call.Need("AZURE_ACCESS_TOKEN")), Api.Header("x-ms-version", "2023-11-03"), Api.Header("x-ms-blob-type", "BlockBlob"));
        foreach (var (name, type, body) in Files(call))
        {
            await api.SendBytes(HttpMethod.Put, Key(call, "AZURE_BLOB_PREFIX", name), Events.Bytes(body, type)).ConfigureAwait(false);
        }

        return $"{container}/{Key(call, "AZURE_BLOB_PREFIX", "report.html")}";
    }

    private static async Task<string?> Server(SinkCall call)
    {
        var address = call.Need("DIFFRA_SERVER_URL").TrimEnd('/');
        var api = call.Api(address, Api.Bearer(await IdentityToken(call, address).ConfigureAwait(false)));

        // The record first: a result on the server always has the record it was made from.
        if (call.Message.Folder is { } folder && Path.Combine(folder, "record.json") is var record && File.Exists(record))
        {
            var bytes = await File.ReadAllBytesAsync(record).ConfigureAwait(false);
            await api.Send(HttpMethod.Post, "api/v1/ingest/records", Events.Bytes(bytes, "application/json")).ConfigureAwait(false);
        }

        await api.Send(HttpMethod.Post, "api/v1/ingest/results", Events.Bytes(Encoding.UTF8.GetBytes(ResultJson.Write(call.Message.Result)), "application/json")).ConfigureAwait(false);
        return $"{address}/p/{call.Message.Context.Host}/{call.Message.Repository}/{call.Message.Result.Commit}";
    }

    /// <summary>A token that proves which run this is. GitHub gives one when asked, and GitLab puts it in a variable.</summary>
    private static async Task<string> IdentityToken(SinkCall call, string address)
    {
        if (call.Variables["DIFFRA_ID_TOKEN"] is { } given)
        {
            return given;
        }

        if (call.Variables["ACTIONS_ID_TOKEN_REQUEST_URL"] is not { } request)
        {
            throw new ApiException("This job has no identity token. It needs id-token: write, which a pull request from a fork never gets.");
        }

        var audience = call.Variables["DIFFRA_SERVER_AUDIENCE"] ?? new Uri(address).GetLeftPart(UriPartial.Authority);
        var answer = await call.Api($"{request}&audience={Uri.EscapeDataString(audience)}", Api.Bearer(call.Need("ACTIONS_ID_TOKEN_REQUEST_TOKEN"))).Get(string.Empty).ConfigureAwait(false);
        return answer.GetProperty("value").GetString() ?? throw new ApiException("The CI host gave no identity token.");
    }

    /// <summary>An object's name, with each part escaped for an address.</summary>
    private static string Key(SinkCall call, string prefix, string name) => string.Join('/',
        [
            .. $"{call.Variables[prefix]}/{call.Message.Repository}".Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString),
            call.Message.Result.Commit,
            Uri.EscapeDataString(call.Message.Workflow),
            name,
        ]);

    private static IEnumerable<(string Name, string Type, byte[] Body)> Files(SinkCall call)
    {
        if (call.Message.Folder is not { } folder)
        {
            throw new ApiException("Give the folder diffra compare wrote, not only the result file.");
        }

        // Only names Diffra writes, so that nothing else left in the folder is uploaded.
        var known = ReportFormats.All.Select(format => (format.File, format.MediaType)).Append(("record.json", "application/json"));
        return known.Where(file => File.Exists(Path.Combine(folder, file.Item1))).Select(file => (file.Item1, file.Item2 + (file.Item2.StartsWith("text/", StringComparison.Ordinal) ? "; charset=utf-8" : string.Empty), File.ReadAllBytes(Path.Combine(folder, file.Item1))));
    }
}

/// <summary>Requests to Amazon's services and stores like S3, signed with Signature Version 4.</summary>
internal static class Aws
{
    public static Task<JsonElement> Send(SinkCall call, string service, string address, byte[] body, string type, params (string Name, string Value)[] headers) => Send(call, service, address, body, type, HttpMethod.Post, headers);

    public static Task<JsonElement> Send(SinkCall call, string service, string address, byte[] body, string type, HttpMethod method, params (string Name, string Value)[] headers)
    {
        var uri = new Uri(address);
        var all = new List<(string Name, string Value)>(headers) { ("content-type", type) };
        if (service == "s3")
        {
            all.Add(("x-amz-content-sha256", Convert.ToHexStringLower(SHA256.HashData(body))));
        }

        if (call.Variables["AWS_SESSION_TOKEN"] is { } session)
        {
            all.Add(("x-amz-security-token", session));
        }

        var signed = Sign(method.Method, uri, all, body, call.Need("AWS_ACCESS_KEY_ID"), call.Need("AWS_SECRET_ACCESS_KEY"), call.Variables["AWS_REGION"] ?? "auto", service, call.Now);
        return call.Api(uri.GetLeftPart(UriPartial.Authority), [.. signed.Where(header => header.Key != "content-type")]).Send(method, uri.PathAndQuery, Events.Bytes(body, type));
    }

    /// <summary>The headers to send: those given, the date, and the signature. The path must already be escaped.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Sign(string method, Uri uri, IEnumerable<(string Name, string Value)> headers, byte[] body, string key, string secret, string region, string service, DateTimeOffset time)
    {
        var stamp = time.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var all = headers.Append(("x-amz-date", stamp)).ToList();
        var canonical = all.Append(("host", uri.IsDefaultPort ? uri.Host : uri.Authority)).OrderBy(header => header.Item1, StringComparer.Ordinal).ToList();
        var names = string.Join(';', canonical.Select(header => header.Item1));
        var query = string.Join('&', uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(pair => pair.Contains('=', StringComparison.Ordinal) ? pair : pair + "=").Order(StringComparer.Ordinal));
        var request = $"{method}\n{uri.AbsolutePath}\n{query}\n{string.Concat(canonical.Select(header => $"{header.Item1}:{header.Item2.Trim()}\n"))}\n{names}\n{Convert.ToHexStringLower(SHA256.HashData(body))}";
        var scope = $"{stamp[..8]}/{region}/{service}/aws4_request";
        var text = $"AWS4-HMAC-SHA256\n{stamp}\n{scope}\n{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(request)))}";
        var signing = new[] { stamp[..8], region, service, "aws4_request" }.Aggregate(Encoding.UTF8.GetBytes("AWS4" + secret), (current, part) => HMACSHA256.HashData(current, Encoding.UTF8.GetBytes(part)));
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(signing, Encoding.UTF8.GetBytes(text)));
        return [.. all.Select(header => Api.Header(header.Item1, header.Item2)), Api.Header("Authorization", $"AWS4-HMAC-SHA256 Credential={key}/{scope}, SignedHeaders={names}, Signature={signature}")];
    }
}
