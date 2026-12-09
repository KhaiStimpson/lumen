using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lumen.Analysis;

/// <summary>The contents of <c>tests/fixtures/triage/&lt;owner&gt;-&lt;repo&gt;-&lt;pr&gt;/labels.json</c>.</summary>
public sealed record TriageLabelSet(IReadOnlyList<TriageLabel> Labels, string? Pr = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static TriageLabelSet Parse(string json) =>
        JsonSerializer.Deserialize<TriageLabelSet>(json, Json) ?? new TriageLabelSet([]);

    public static TriageLabelSet Load(string path) => Parse(File.ReadAllText(path));

    public string ToJson() => JsonSerializer.Serialize(this, Json);
}
