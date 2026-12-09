using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lumen.Roslyn.Slicing.Report;

/// <summary>An export: the report's text when it passed the leak check, or where it would have leaked.</summary>
public sealed record SlicingReportExport(string Text, ReportLeak? Leak)
{
    public bool Passed => Leak is null;
}

/// <summary>Builds the report, writes it as indented JSON and runs the leak check on exactly that text.</summary>
public static class SlicingReportWriter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,

        // Plain characters ("3+", "4-10") stay readable: the user audits this file before it leaves the machine.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// The report for one slicing run. <paramref name="extraNames"/> are names outside the index that must not appear
    /// either (repository, owner, branches, clone path, title, author). Text is empty when the check fails.
    /// </summary>
    public static SlicingReportExport Export(SlicingReportInput input, IEnumerable<string> extraNames, Random? random = null)
    {
        BuiltReport built = SlicingReportBuilder.Build(input, random ?? new Random(System.Security.Cryptography.RandomNumberGenerator.GetInt32(int.MaxValue)));
        string text = Serialize(built.Report);
        Dictionary<string, string> tokens = ReportLeakCheck.RepositoryTokens(input.Graph.Index, input.Facts.Select(f => f.Path), input.Result, extraNames);
        ReportLeak? leak = ReportLeakCheck.Check(text, tokens, built.StandIns);
        return leak is null ? new SlicingReportExport(text, null) : new SlicingReportExport("", leak);
    }

    public static string Serialize(SlicingReport report) => JsonSerializer.Serialize(report, Json) + Environment.NewLine;

    /// <summary>A file name to suggest when saving: no names, only the date.</summary>
    public static string SuggestedFileName(DateTimeOffset now) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"slicing-report-{now:yyyyMMdd-HHmm}.json");
}
