using Lumen.Domain;

namespace Lumen.Triage;

/// <summary>Base (merge-base) and head texts of the changed files, keyed by head path.</summary>
public sealed class TriageSources(IReadOnlyDictionary<string, string> baseTexts, IReadOnlyDictionary<string, string> headTexts)
{
    /// <summary>Files larger than this are not loaded; their hunks simply are not proven mechanical.</summary>
    public const int MaxFileChars = 1_000_000;

    public static readonly TriageSources None = new(new Dictionary<string, string>(), new Dictionary<string, string>());

    public string? Base(string path) => baseTexts.TryGetValue(path, out string? text) ? text : null;

    public string? Head(string path) => headTexts.TryGetValue(path, out string? text) ? text : null;

    public IEnumerable<string> Paths => headTexts.Keys.Union(baseTexts.Keys, StringComparer.Ordinal);

    /// <summary>Reads both sides of every changed, non-binary, non-mechanical file (and migrations). A file that cannot be read is left out.</summary>
    public static async Task<TriageSources> LoadAsync(PullRequestSnapshot snapshot, IPullRequestCheckout checkout, CancellationToken cancellationToken)
    {
        // Migrations are mechanical files, but their dangerous operations are pulled out, so they are read too.
        List<ChangedFile> files = snapshot.Files.Where(f => !f.IsBinary && (!f.Mechanical.IsMechanical || f.Mechanical.Reason == MechanicalClassifier.MigrationReason)).ToList();
        List<ChangedFile> baseFiles = files.Where(f => f.Kind != FileChangeKind.Added).ToList();
        List<ChangedFile> headFiles = files.Where(f => f.Kind != FileChangeKind.Deleted).ToList();
        try
        {
            IReadOnlyDictionary<string, string> baseRead = await checkout.ReadBaseFilesAsync([.. baseFiles.Select(f => f.OldPath ?? f.Path)], cancellationToken).ConfigureAwait(false);
            IReadOnlyDictionary<string, string> headRead = await checkout.ReadHeadFilesAsync([.. headFiles.Select(f => f.Path)], cancellationToken).ConfigureAwait(false);
            Dictionary<string, string> baseTexts = baseFiles
                .Where(f => baseRead.TryGetValue(f.OldPath ?? f.Path, out string? t) && t.Length <= MaxFileChars)
                .ToDictionary(f => f.Path, f => baseRead[f.OldPath ?? f.Path], StringComparer.Ordinal);
            Dictionary<string, string> headTexts = headFiles
                .Where(f => headRead.TryGetValue(f.Path, out string? t) && t.Length <= MaxFileChars)
                .ToDictionary(f => f.Path, f => headRead[f.Path], StringComparer.Ordinal);
            return new TriageSources(baseTexts, headTexts);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Unreadable sources only cost proofs; hunks fall back to "not mechanical".
            return None;
        }
    }
}
