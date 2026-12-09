using System.Security.Cryptography;
using System.Text;

namespace Lumen.Domain;

public sealed record Slice(string Id, string Title, SliceKind Kind, string SeedPath, IReadOnlyList<SliceFile> Files)
{
    public SeedKind? Seed { get; init; }

    public IReadOnlyList<string> Sections { get; init; } = [];

    public IReadOnlyList<SliceEdge> PossibleLinks { get; init; } = [];

    public IReadOnlyList<SliceEdge> PageLinks { get; init; } = [];

    /// <summary>One line under the title: who uses a shared group, what reaches a group, what a supporting group holds.</summary>
    public string Caption { get; init; } = "";

    /// <summary>Ids of the shared groups this slice uses: its files there are read once, in that group.</summary>
    public IReadOnlyList<string> Uses { get; init; } = [];

    /// <summary>A slice's id is derived from what it is (its kind and seed), so marks and URLs survive a re-analysis.</summary>
    public static string IdFor(SliceKind kind, string seed) =>
        "s" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{kind}|{seed}")))[..12].ToLowerInvariant();
}
