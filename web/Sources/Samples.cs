using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Diffra.Engine;
using Diffra.Protocol;

namespace Diffra.Web.Sources;

/// <summary>Shows data that no commit has recorded yet.</summary>
public static class Samples
{
    private static readonly string Commit = new('0', 40);
    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static DatasetValues View(string data)
    {
        var entry = RecordEntries.Parse($$"""{"schema":"{{RecordEntries.SchemaId}}","project":"main","dataset":"sample","commit":"{{Commit}}","job":{"name":"page","attempt":1},"status":"recorded","sources":[{"path":"sample","format":"sample","sha256":"{{new string('0', 64)}}"}],"data":{{data}}}""");
        return RecordView.Of([new CommitRecord(Commit, DateTimeOffset.UnixEpoch, [entry])], Shapes.Empty).Datasets.Single();
    }

    public static string Indented(string json, int maximum)
    {
        var text = JsonNode.Parse(json)!.ToJsonString(Readable);
        return text.Length <= maximum ? text : text[..maximum] + "\n…";
    }
}
