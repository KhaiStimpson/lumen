namespace Lumen.Domain;

/// <summary>
/// A local clone reviewed read-only: <see cref="BaseRef"/> against a branch (<see cref="HeadRef"/>) or the working tree.
/// </summary>
public sealed record LocalBranchTarget : ReviewTarget
{
    public LocalBranchTarget(string clonePath, string baseRef, LocalHeadKind headKind, string? headRef = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clonePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseRef);
        if (headKind == LocalHeadKind.Branch)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(headRef);
        }

        ClonePath = Normalise(clonePath);
        BaseRef = baseRef.Trim();
        HeadKind = headKind;
        HeadRef = headKind == LocalHeadKind.Branch ? headRef!.Trim() : null;
    }

    public string ClonePath { get; }

    public string BaseRef { get; }

    public LocalHeadKind HeadKind { get; }

    /// <summary>The branch for <see cref="LocalHeadKind.Branch"/>; null for the working tree.</summary>
    public string? HeadRef { get; }

    public string FolderName => ClonePath.TrimEnd('/').Split('/')[^1];

    public override string Key => $"local:{ClonePath}|{BaseRef}|{HeadKind}" + (HeadRef is null ? "" : ":" + HeadRef);

    public override string DisplayName => $"{FolderName} · {HeadRef ?? "working tree"} vs {BaseRef}";

    public override bool CanPost => false;

    /// <summary>
    /// The pull-request-shaped key local sessions carry through code written for pull requests: owner "local", the
    /// folder name plus a hash of <see cref="Key"/> (two targets on one clone stay apart), number 0. Never sent to
    /// GitHub (<see cref="CanPost"/> is false).
    /// </summary>
    public PullRequestKey SyntheticKey => new(new RepositoryRef("local", $"{SafeName(FolderName)}-{ShortHash(Key)}"), 0);

    private static string SafeName(string name)
    {
        string safe = new string([.. name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '-')]).Trim('-', '.');
        return safe.Length == 0 ? "clone" : safe.Length > 60 ? safe[..60] : safe;
    }

    private static string ShortHash(string text) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..8].ToLowerInvariant();

    /// <summary>Forward slashes, no trailing slash, lower-case drive letter: one clone, one key.</summary>
    public static string Normalise(string path)
    {
        string full = path.Trim().Replace('\\', '/').TrimEnd('/');
        return full.Length >= 2 && full[1] == ':' ? char.ToLowerInvariant(full[0]) + full[1..] : full;
    }
}
