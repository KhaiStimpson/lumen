namespace Lumen.Code.Symbols;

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
            if (t.Length < 2)
            {
                return new VersionRange(null, true, null, true, null);
            }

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
