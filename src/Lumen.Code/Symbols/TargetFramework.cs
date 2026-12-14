using System.Globalization;

namespace Lumen.Code.Symbols;

/// <summary>
/// A target framework moniker read from a project file or a package folder: "net10.0", "net8.0-windows",
/// "netcoreapp3.1", "netstandard2.0", "net48", "net4.7.2", or a legacy "v4.7.2".
/// </summary>
public sealed record TargetFramework(FrameworkFamily Family, Version Version, string Platform = "")
{
    public static readonly TargetFramework Unknown = new(FrameworkFamily.Unknown, new Version(0, 0));

    // A moniker comes from a pull request's project file: a major version past this is nonsense, not a framework.
    private const int MaxMajor = 99;

    public bool IsKnown => Family != FrameworkFamily.Unknown;

    /// <summary>"net10.0", "netstandard2.0", "net48": the folder name a package uses for this framework.</summary>
    public string Moniker => Family switch
    {
        FrameworkFamily.NetCore when Version.Major >= 5 => $"net{Version.Major}.{Version.Minor}" + (Platform.Length > 0 ? "-" + Platform : ""),
        FrameworkFamily.NetCore => $"netcoreapp{Version.Major}.{Version.Minor}",
        FrameworkFamily.NetStandard => $"netstandard{Version.Major}.{Version.Minor}",
        FrameworkFamily.NetFramework => "net" + Version.Major + Version.Minor + (Version.Build > 0 ? Version.Build.ToString(CultureInfo.InvariantCulture) : ""),
        _ => "unknown",
    };

    public override string ToString() => Moniker;

    /// <summary>Parses a moniker; unknown or unsupported ones (portable profiles, uap, Xamarin) give <see cref="Unknown"/>.</summary>
    public static TargetFramework Parse(string? text)
    {
        TargetFramework parsed = ParseMoniker(text);
        return parsed.Version.Major > MaxMajor ? Unknown : parsed;
    }

    private static TargetFramework ParseMoniker(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Unknown;
        }

        string moniker = text.Trim().ToLowerInvariant();
        string platform = "";
        int dash = moniker.IndexOf('-', StringComparison.Ordinal);
        if (dash > 0)
        {
            platform = moniker[(dash + 1)..];
            moniker = moniker[..dash];

            // "net8.0-windows10.0.19041" → "windows".
            int digit = platform.AsSpan().IndexOfAnyInRange('0', '9');
            if (digit > 0)
            {
                platform = platform[..digit];
            }
        }

        if (moniker.StartsWith('v') && TryVersion(moniker[1..], out Version? legacy))
        {
            return new TargetFramework(FrameworkFamily.NetFramework, legacy);
        }

        if (moniker.StartsWith("netstandard", StringComparison.Ordinal))
        {
            return TryVersion(moniker["netstandard".Length..], out Version? v) ? new TargetFramework(FrameworkFamily.NetStandard, v) : Unknown;
        }

        if (moniker.StartsWith("netcoreapp", StringComparison.Ordinal))
        {
            return TryVersion(moniker["netcoreapp".Length..], out Version? v) ? new TargetFramework(FrameworkFamily.NetCore, v) : Unknown;
        }

        if (!moniker.StartsWith("net", StringComparison.Ordinal) || moniker.Length < 4 || !char.IsAsciiDigit(moniker[3]))
        {
            return Unknown;
        }

        string rest = moniker[3..];
        if (rest.Contains('.', StringComparison.Ordinal))
        {
            // "net5.0" and later are .NET; "net4.7.2" is the dotted form of .NET Framework.
            if (!TryVersion(rest, out Version? dotted))
            {
                return Unknown;
            }

            return dotted.Major >= 5 ? new TargetFramework(FrameworkFamily.NetCore, dotted, platform) : new TargetFramework(FrameworkFamily.NetFramework, dotted);
        }

        // "net48", "net472", "net45", "net20": digits are major, minor, build.
        if (!rest.All(char.IsAsciiDigit))
        {
            return Unknown;
        }

        int major = rest[0] - '0';
        int minor = rest.Length > 1 ? rest[1] - '0' : 0;
        int build = 0;
        if (rest.Length > 2 && !int.TryParse(rest[2..], NumberStyles.None, CultureInfo.InvariantCulture, out build))
        {
            return Unknown;
        }

        return major >= 5
            ? new TargetFramework(FrameworkFamily.NetCore, new Version(major, minor), platform)
            : new TargetFramework(FrameworkFamily.NetFramework, build > 0 ? new Version(major, minor, build) : new Version(major, minor));
    }

    private static bool TryVersion(string text, out Version version)
    {
        if (text.All(c => char.IsAsciiDigit(c) || c == '.') && Version.TryParse(text.Contains('.', StringComparison.Ordinal) ? text : text + ".0", out Version? parsed))
        {
            version = parsed;
            return true;
        }

        version = new Version(0, 0);
        return false;
    }

    /// <summary>
    /// How well a package built for <paramref name="asset"/> fits this target: higher is better, null when NuGet would
    /// not use it. Same family nearest version first; .NET then takes .NET Standard, then .NET Framework (NuGet's asset
    /// target fallback); .NET Framework 4.6.1 and later takes .NET Standard 2.0 and earlier.
    /// </summary>
    public int? Fit(TargetFramework asset)
    {
        if (!IsKnown || !asset.IsKnown)
        {
            return null;
        }

        if (asset.Platform.Length > 0 && asset.Platform != Platform)
        {
            return null;
        }

        // Clamped so a rank stays inside its tier and can't overflow, whatever version a record was built with.
        static int Rank(Version v) => (Math.Min(v.Major, MaxMajor) * 100) + (Math.Min(v.Minor, 9) * 10) + Math.Clamp(v.Build, 0, 9);
        switch (Family, asset.Family)
        {
            case (FrameworkFamily.NetCore, FrameworkFamily.NetCore) when asset.Version <= Version:
                return 30_000 + Rank(asset.Version) + (asset.Platform.Length > 0 ? 5 : 0);
            case (FrameworkFamily.NetCore, FrameworkFamily.NetStandard):
                return 20_000 + Rank(asset.Version);
            case (FrameworkFamily.NetCore, FrameworkFamily.NetFramework) when Version.Major >= 3 && asset.Version >= new Version(4, 6, 1):
                return 10_000 + Rank(asset.Version);
            case (FrameworkFamily.NetStandard, FrameworkFamily.NetStandard) when asset.Version <= Version:
                return 30_000 + Rank(asset.Version);
            case (FrameworkFamily.NetFramework, FrameworkFamily.NetFramework) when asset.Version <= Version:
                return 30_000 + Rank(asset.Version);
            case (FrameworkFamily.NetFramework, FrameworkFamily.NetStandard) when Version >= new Version(4, 6, 1) && asset.Version <= new Version(2, 0):
                return 20_000 + Rank(asset.Version);
            case (FrameworkFamily.NetFramework, FrameworkFamily.NetStandard) when Version >= new Version(4, 5) && asset.Version <= new Version(1, 1):
                return 20_000 + Rank(asset.Version);
            default:
                return null;
        }
    }

    /// <summary>The best of <paramref name="candidates"/> for this target, or null when none fits.</summary>
    public T? Best<T>(IEnumerable<T> candidates, Func<T, TargetFramework> frameworkOf)
        where T : class =>
        candidates.Select(c => (Item: c, Fit: Fit(frameworkOf(c)))).Where(x => x.Fit is not null).OrderByDescending(x => x.Fit).Select(x => x.Item).FirstOrDefault();

    /// <summary>The preprocessor symbols the SDK defines for this framework (NET, NET8_0, NET8_0_OR_GREATER, NETFRAMEWORK…).</summary>
    public IEnumerable<string> PreprocessorSymbols()
    {
        switch (Family)
        {
            case FrameworkFamily.NetCore:
                yield return "NETCOREAPP";
                if (Version.Major >= 5)
                {
                    yield return "NET";
                    yield return $"NET{Version.Major}_{Version.Minor}";
                    for (int major = 5; major <= Math.Min(Version.Major, MaxMajor); major++)
                    {
                        yield return $"NET{major}_0_OR_GREATER";
                    }
                }
                else
                {
                    yield return $"NETCOREAPP{Version.Major}_{Version.Minor}";
                }

                foreach (string core in new[] { "1_0", "1_1", "2_0", "2_1", "2_2", "3_0", "3_1" })
                {
                    if (Version.Major >= 5 || new Version(core.Replace('_', '.')) <= Version)
                    {
                        yield return $"NETCOREAPP{core}_OR_GREATER";
                    }
                }

                if (Platform.Length > 0)
                {
                    yield return Platform.ToUpperInvariant();
                }

                break;
            case FrameworkFamily.NetStandard:
                yield return "NETSTANDARD";
                yield return $"NETSTANDARD{Version.Major}_{Version.Minor}";
                foreach (string standard in new[] { "1_0", "1_1", "1_2", "1_3", "1_4", "1_5", "1_6", "2_0", "2_1" })
                {
                    if (new Version(standard.Replace('_', '.')) <= Version)
                    {
                        yield return $"NETSTANDARD{standard}_OR_GREATER";
                    }
                }

                break;
            case FrameworkFamily.NetFramework:
                yield return "NETFRAMEWORK";
                string own = Moniker.ToUpperInvariant();
                yield return own;
                foreach (string framework in new[] { "20", "35", "40", "45", "451", "452", "46", "461", "462", "47", "471", "472", "48", "481" })
                {
                    if (Parse("net" + framework).Version <= Version)
                    {
                        yield return $"NET{framework}_OR_GREATER";
                    }
                }

                break;
        }
    }
}
