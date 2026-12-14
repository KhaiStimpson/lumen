using System.Globalization;

namespace Lumen.Code.Symbols;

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
        if (parts.Length is < 1 or > 4 || parts.Any(p => p.Length == 0 || !p.All(char.IsAsciiDigit)))
        {
            return null;
        }

        int[] values = [0, 0, 0, 0];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out values[i]))
            {
                return null;
            }
        }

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
