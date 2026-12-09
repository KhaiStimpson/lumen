using System.Security.Cryptography;
using System.Text;

namespace Lumen.Domain;

/// <summary>
/// A deterministic fact about one line: no tier, no score, never reorders anything. <see cref="Message"/> says only
/// what the detector found. Identity is (kind, member, normalised line), so it survives pushes that move the line.
/// </summary>
public sealed record RedFlag(FlagKind Kind, string Path, DiffSide Side, int Line, string Message)
{
    /// <summary>The enclosing member ("Type.Member"), or empty at file level.</summary>
    public string Member { get; init; } = "";

    /// <summary>The flagged line with whitespace collapsed; part of the identity.</summary>
    public string NormalisedLine { get; init; } = "";

    public string Id => "f" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Kind}|{Path}|{Member}|{NormalisedLine}")))[..12].ToLowerInvariant();

    public static string Normalise(string line) => string.Join(' ', line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
