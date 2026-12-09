using System.Text;
using Lumen.Domain;

namespace Lumen.Engine.Tests;

/// <summary>A directory on disk standing in for a checkout; the "diff" is every file under /new/ as an added file.</summary>
internal sealed class DirectoryCheckout(string root, IReadOnlyDictionary<string, string> addedFiles) : IPullRequestCheckout
{
    public string RootPath => root;

    public string BaseSha => WorkerScenario.BaseSha;

    public string HeadSha => WorkerScenario.HeadSha;

    public string MergeBaseSha => WorkerScenario.BaseSha;

    public Task<string> GetDiffAsync(CancellationToken cancellationToken)
    {
        StringBuilder diff = new();
        foreach ((string path, string text) in addedFiles)
        {
            string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
            diff.Append(System.Globalization.CultureInfo.InvariantCulture, $"diff --git a/{path} b/{path}\nnew file mode 100644\n--- /dev/null\n+++ b/{path}\n@@ -0,0 +1,{lines.Length} @@\n");
            foreach (string line in lines)
            {
                diff.Append('+').Append(line).Append('\n');
            }
        }

        return Task.FromResult(diff.ToString());
    }

    public async Task<string?> ReadBaseFileAsync(string path, CancellationToken cancellationToken) =>
        addedFiles.ContainsKey(path) ? null : await File.ReadAllTextAsync(Path.Combine(root, path), cancellationToken);

    /// <summary>The base is the directory without the added files (read one at a time, through the port's default).</summary>
    public async Task<IReadOnlyList<string>?> ListBaseFilesAsync(CancellationToken cancellationToken) =>
        [.. (await ((IPullRequestCheckout)this).ListHeadFilesAsync(cancellationToken)).Where(p => !addedFiles.ContainsKey(p))];

    public async Task<string?> ReadHeadFileAsync(string path, CancellationToken cancellationToken)
    {
        string full = Path.Combine(root, path);
        return File.Exists(full) ? await File.ReadAllTextAsync(full, cancellationToken) : null;
    }
}
