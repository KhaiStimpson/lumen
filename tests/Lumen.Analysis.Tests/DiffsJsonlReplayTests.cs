using Lumen.Analysis.Tests.Support;
using Lumen.Domain;

namespace Lumen.Analysis.Tests;

/// <summary>The recorded <c>diffs.jsonl</c> replay format, read back into changed files.</summary>
public sealed class DiffsJsonlReplayTests
{
    private static string DiffsPath => Path.Combine(AppContext.BaseDirectory, "fixtures", "contoso-shop-42", "diffs.jsonl");

    [Fact]
    public void DiffsJsonlReplayParsesTheRecordedPullRequest()
    {
        IReadOnlyList<ChangedFile> files = DiffsJsonl.Load(DiffsPath);

        Assert.Equal(69, files.Count);
        Assert.Contains(files, f => f.Path.EndsWith("LegacyCsvImporter.cs", StringComparison.Ordinal) && f.Additions == 104 && f.Deletions == 30);
        Assert.Contains(files, f => f.Path.EndsWith("InvoiceExportService.cs", StringComparison.Ordinal) && f.Kind == FileChangeKind.Added);
    }
}
