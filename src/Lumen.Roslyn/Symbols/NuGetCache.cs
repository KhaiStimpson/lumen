using System.Collections.Concurrent;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Lumen.Roslyn.Symbols;

/// <summary>A NuGet version: up to four numbers and an optional prerelease label, compared as NuGet does.</summary>
public sealed record NuGetVersion(Version Number, string Prerelease) : IComparable<NuGetVersion>
{
    public static NuGetVersion? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string core = text.Trim().Split('+')[0];
        int dash = core.IndexOf('-', StringComparison.Ordinal);
        string label = dash < 0 ? "" : core[(dash + 1)..];
        string numbers = dash < 0 ? core : core[..dash];
        string[] parts = numbers.Split('.');
        if (parts.Length is < 1 or > 4 || parts.Any(p => p.Length == 0 || !p.All(char.IsDigit)))
        {
            return null;
        }

        int[] values = parts.Select(p => int.Parse(p, CultureInfo.InvariantCulture)).Concat(Enumerable.Repeat(0, 4 - parts.Length)).ToArray();
        return new NuGetVersion(new Version(values[0], values[1], values[2], values[3]), label);
    }

    public int CompareTo(NuGetVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        int byNumber = Number.CompareTo(other.Number);
        if (byNumber != 0)
        {
            return byNumber;
        }

        // A release sorts after any of its prereleases.
        if (Prerelease.Length == 0 || other.Prerelease.Length == 0)
        {
            return (Prerelease.Length == 0 ? 1 : 0) - (other.Prerelease.Length == 0 ? 1 : 0);
        }

        string[] mine = Prerelease.Split('.');
        string[] theirs = other.Prerelease.Split('.');
        for (int i = 0; i < Math.Min(mine.Length, theirs.Length); i++)
        {
            bool bothNumbers = int.TryParse(mine[i], NumberStyles.None, CultureInfo.InvariantCulture, out int a) & int.TryParse(theirs[i], NumberStyles.None, CultureInfo.InvariantCulture, out int b);
            int c = bothNumbers ? a.CompareTo(b) : string.Compare(mine[i], theirs[i], StringComparison.OrdinalIgnoreCase);
            if (c != 0)
            {
                return c;
            }
        }

        return mine.Length.CompareTo(theirs.Length);
    }

    public static bool operator <(NuGetVersion left, NuGetVersion right) => left.CompareTo(right) < 0;

    public static bool operator >(NuGetVersion left, NuGetVersion right) => left.CompareTo(right) > 0;

    public static bool operator <=(NuGetVersion left, NuGetVersion right) => left.CompareTo(right) <= 0;

    public static bool operator >=(NuGetVersion left, NuGetVersion right) => left.CompareTo(right) >= 0;
}

/// <summary>A version as a project or nuspec writes it: "1.2.3" (at least), "[1.2.3]", "[1.0,2.0)", "1.*", "*".</summary>
public sealed record VersionRange(NuGetVersion? Min, bool MinInclusive, NuGetVersion? Max, bool MaxInclusive, string? FloatPrefix)
{
    public static VersionRange Parse(string? text)
    {
        string t = (text ?? "").Trim();
        if (t.Length == 0 || t == "*")
        {
            return new VersionRange(null, true, null, true, "");
        }

        if (t.EndsWith('*'))
        {
            return new VersionRange(NuGetVersion.Parse(t.TrimEnd('*', '.', '-')), true, null, true, t.TrimEnd('*'));
        }

        if (t[0] is '[' or '(')
        {
            bool minInclusive = t[0] == '[';
            bool maxInclusive = t[^1] == ']';
            string[] inner = t[1..^1].Split(',');
            if (inner.Length == 1)
            {
                NuGetVersion? exact = NuGetVersion.Parse(inner[0]);
                return new VersionRange(exact, true, exact, true, null);
            }

            return new VersionRange(NuGetVersion.Parse(inner[0]), minInclusive, NuGetVersion.Parse(inner[1]), maxInclusive, null);
        }

        return new VersionRange(NuGetVersion.Parse(t), true, null, true, null);
    }

    public bool Satisfies(NuGetVersion version)
    {
        if (FloatPrefix is { Length: > 0 } prefix && !Format(version).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (Min is not null && (MinInclusive ? version < Min : version <= Min))
        {
            return false;
        }

        return Max is null || (MaxInclusive ? version <= Max : version < Max);
    }

    private static string Format(NuGetVersion v) => v.Number.ToString(v.Number.Revision > 0 ? 4 : 3) + (v.Prerelease.Length > 0 ? "-" + v.Prerelease : "");
}

/// <summary>The packages resolved for one project: compile assemblies, and which packages were found or missing.</summary>
public sealed record PackageResolution(IReadOnlyList<string> Assemblies, IReadOnlyList<string> Found, IReadOnlyList<string> Missing, IReadOnlyList<string> OtherVersion);

/// <summary>
/// Resolves package references against the NuGet global packages folder only: never restores or downloads. Each
/// package's compile assets (<c>ref/</c>, else <c>lib/</c>) are picked for the project's framework, and its
/// <c>.nuspec</c> dependencies are walked; direct references keep their version, a transitive package takes the
/// highest version asked for. A framework assembly always wins over a package assembly of the same name.
/// </summary>
public sealed class NuGetCache(string root)
{
    private static readonly HashSet<string> NotWalked = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.NETCore.Platforms", "Microsoft.NETCore.Targets", "NETStandard.Library", "Microsoft.NETCore.App", "Microsoft.AspNetCore.App",
        "Microsoft.AspNetCore.All", "Microsoft.WindowsDesktop.App", "Microsoft.NET.Test.Sdk", "Microsoft.CodeCoverage", "coverlet.collector",
    };

    private readonly ConcurrentDictionary<string, string[]> _versions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<(string Folder, string Framework), PackageAssets> _assets = new();

    public string Root { get; } = root;

    private sealed record PackageAssets(IReadOnlyList<string> Assemblies, IReadOnlyList<(string Id, string Version)> Dependencies);

    public PackageResolution Resolve(IEnumerable<PackageRequest> direct, TargetFramework framework, IReadOnlySet<string> frameworkAssemblies)
    {
        Dictionary<string, (NuGetVersion? Version, string Folder)> chosen = new Dictionary<string, (NuGetVersion? Version, string Folder)>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> pinned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        SortedSet<string> missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        SortedSet<string> otherVersion = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        Queue<(string Id, string Version, bool Direct)> queue = new Queue<(string Id, string Version, bool Direct)>();
        foreach (PackageRequest request in direct)
        {
            queue.Enqueue((request.Id, request.Version, true));
        }

        int steps = 0;
        while (queue.Count > 0 && steps++ < 5_000)
        {
            (string id, string versionText, bool isDirect) = queue.Dequeue();
            if (framework.Family == FrameworkFamily.NetCore && (NotWalked.Contains(id) || id.StartsWith("runtime.", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            VersionRange range = VersionRange.Parse(versionText);
            if (chosen.TryGetValue(id, out (NuGetVersion? Version, string Folder) existing))
            {
                // A direct reference keeps its version; a transitive one moves up when something needs a newer one.
                if (pinned.Contains(id) || range.Min is null || existing.Version is null || range.Min <= existing.Version)
                {
                    continue;
                }
            }

            (string? folder, NuGetVersion? version, bool exact) = Pick(id, range);
            if (folder is null)
            {
                if (!chosen.ContainsKey(id))
                {
                    missing.Add(versionText.Length > 0 ? $"{id} {versionText}" : id);
                }

                continue;
            }

            if (!exact)
            {
                otherVersion.Add($"{id} {versionText} (used {Path.GetFileName(folder)})");
            }

            chosen[id] = (version, folder);
            if (isDirect)
            {
                pinned.Add(id);
            }

            foreach ((string Id, string Version) dependency in Assets(folder, framework).Dependencies)
            {
                queue.Enqueue((dependency.Id, dependency.Version, false));
            }
        }

        Dictionary<string, string> assemblies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string _, (NuGetVersion? _, string folder)) in chosen.OrderBy(kv => pinned.Contains(kv.Key) ? 0 : 1))
        {
            foreach (string dll in Assets(folder, framework).Assemblies)
            {
                string name = Path.GetFileNameWithoutExtension(dll);
                if (!frameworkAssemblies.Contains(name))
                {
                    assemblies.TryAdd(name, dll);
                }
            }
        }

        return new PackageResolution(
            [.. assemblies.Values],
            [.. chosen.Select(kv => $"{kv.Key} {Path.GetFileName(kv.Value.Folder)}").Order(StringComparer.OrdinalIgnoreCase)],
            [.. missing],
            [.. otherVersion]);
    }

    /// <summary>The installed folder for a package: the exact version, else the lowest that satisfies, else the newest.</summary>
    private (string? Folder, NuGetVersion? Version, bool Exact) Pick(string id, VersionRange range)
    {
        string[] installed = _versions.GetOrAdd(id, Installed);
        if (installed.Length == 0)
        {
            return (null, null, false);
        }

        List<(string Folder, NuGetVersion? Version)> parsed = installed.Select(f => (Folder: f, Version: NuGetVersion.Parse(Path.GetFileName(f)))).Where(x => x.Version is not null).ToList();
        List<(string Folder, NuGetVersion? Version)> satisfying = parsed.Where(x => range.Satisfies(x.Version!)).OrderBy(x => x.Version).ToList();
        if (satisfying.Count > 0)
        {
            (string Folder, NuGetVersion? Version) pick = range.FloatPrefix is not null ? satisfying[^1] : satisfying[0];
            return (pick.Folder, pick.Version, true);
        }

        (string Folder, NuGetVersion? Version) newest = parsed.OrderByDescending(x => x.Version).FirstOrDefault();
        return newest.Folder is null ? (null, null, false) : (newest.Folder, newest.Version, false);
    }

    /// <summary>
    /// True for what can be a package id (or a framework pack's name): letters, digits, '.', '_' and '-', at most 100 of
    /// them, and not only dots. Ids come from the project files under review and become folder names, so anything else
    /// (a separator, a drive, a network share, "..") is not looked up at all.
    /// </summary>
    public static bool IsPackageId(string? id) =>
        id is { Length: > 0 and <= 100 }
        && id.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-')
        && id.Any(c => c != '.');

    private string[] Installed(string id)
    {
        if (!IsPackageId(id))
        {
            return [];
        }

        string folder = Path.Combine(Root, id.ToLowerInvariant());
        if (!Directory.Exists(folder))
        {
            return [];
        }

        // A folder without its .nupkg.metadata or .nuspec is an interrupted restore: not used.
        return [.. Directory.GetDirectories(folder).Where(v => File.Exists(Path.Combine(v, ".nupkg.metadata")) || Directory.EnumerateFiles(v, "*.nuspec").Any())];
    }

    private PackageAssets Assets(string folder, TargetFramework framework) => _assets.GetOrAdd((folder, framework.Moniker), key => ReadAssets(key.Folder, framework));

    private static PackageAssets ReadAssets(string folder, TargetFramework framework)
    {
        List<string> assemblies = new List<string>();
        foreach (string kind in new[] { "ref", "lib" })
        {
            string root = Path.Combine(folder, kind);
            if (!Directory.Exists(root))
            {
                continue;
            }

            string? best = framework.Best(Directory.GetDirectories(root), d => TargetFramework.Parse(Path.GetFileName(d)));
            if (best is not null)
            {
                assemblies.AddRange(Directory.GetFiles(best, "*.dll"));
                break;
            }
        }

        List<(string, string)> dependencies = new List<(string, string)>();
        string? nuspec = Directory.EnumerateFiles(folder, "*.nuspec").FirstOrDefault();
        if (nuspec is not null)
        {
            try
            {
                XDocument document = XDocument.Load(nuspec);
                XElement? element = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "dependencies");
                if (element is not null)
                {
                    List<XElement> groups = element.Elements().Where(e => e.Name.LocalName == "group").ToList();
                    IEnumerable<XElement> chosen = element.Elements().Where(e => e.Name.LocalName == "dependency");
                    if (groups.Count > 0)
                    {
                        XElement? group = framework.Best(groups.Where(g => g.Attribute("targetFramework") is not null), g => NuspecFramework((string)g.Attribute("targetFramework")!))
                            ?? groups.FirstOrDefault(g => g.Attribute("targetFramework") is null);
                        chosen = group?.Elements().Where(e => e.Name.LocalName == "dependency") ?? [];
                    }

                    foreach (XElement dependency in chosen)
                    {
                        if ((string?)dependency.Attribute("id") is { Length: > 0 } id
                            && !((string?)dependency.Attribute("exclude") ?? "").Contains("Compile", StringComparison.OrdinalIgnoreCase))
                        {
                            dependencies.Add((id, (string?)dependency.Attribute("version") ?? ""));
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
            {
                // A package whose nuspec can't be read still gives its assemblies.
            }
        }

        return new PackageAssets(assemblies, dependencies);
    }

    /// <summary>".NETStandard2.0", ".NETFramework4.6.1", ".NETCoreApp3.1", "net6.0" → a framework.</summary>
    public static TargetFramework NuspecFramework(string text)
    {
        string t = text.Trim();
        foreach ((string prefix, string moniker) in new[] { (".NETStandard", "netstandard"), (".NETCoreApp", "netcoreapp"), (".NETFramework", "v"), ("net", "net") })
        {
            if (t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && prefix != "net")
            {
                string version = t[prefix.Length..];
                if (prefix == ".NETCoreApp" && Version.TryParse(version, out Version? core) && core.Major >= 5)
                {
                    return TargetFramework.Parse("net" + version);
                }

                return TargetFramework.Parse(moniker + version);
            }
        }

        return TargetFramework.Parse(t);
    }
}
