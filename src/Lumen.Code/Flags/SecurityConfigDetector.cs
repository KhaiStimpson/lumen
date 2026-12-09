using System.Globalization;
using System.Text.RegularExpressions;
using Lumen.Domain;
using Microsoft.CodeAnalysis;
using static Lumen.Code.Flags.RedFlags;

namespace Lumen.Code.Flags;

/// <summary>
/// Security config: CORS, cookie, HTTPS/HSTS or authentication options changed in Program.cs/Startup.cs or
/// appsettings*.json. One flag per area per file, on its most telling line; other appsettings edits are not flagged.
/// </summary>
public sealed partial class SecurityConfigDetector : IRedFlagDetector
{
    private enum Area
    {
        Cors,
        Cookies,
        Https,
        Authentication,
    }

    /// <summary>Per area: keywords from the most telling (a loosening) to the merely relevant.</summary>
    private static readonly (Area Area, string[] Keywords)[] CodeKeywords =
    [
        (Area.Cors, ["AllowAnyOrigin", "SetIsOriginAllowed", "AllowCredentials", "WithOrigins", "AllowAnyMethod", "AllowAnyHeader", "WithMethods", "AddCors", "UseCors", "EnableCors"]),
        (Area.Cookies, ["SameSite", "SecurePolicy", "HttpOnly", "Cookie.Secure", "ExpireTimeSpan", "SlidingExpiration", "Cookie."]),
        (Area.Https, ["UseHsts", "UseHttpsRedirection", "AddHsts", "RequireHttpsMetadata", "MaxAge", "IncludeSubDomains"]),
        (Area.Authentication, ["ValidateIssuer", "ValidateAudience", "ValidateLifetime", "ValidateIssuerSigningKey", "RequireSignedTokens", "AddJwtBearer", "AddAuthentication", "AddCookie", "AddOpenIdConnect", "UseAuthentication"]),
    ];

    private static readonly (Area Area, string[] Keys)[] SettingKeys =
    [
        (Area.Cors, ["Cors", "AllowedOrigins", "Origins"]),
        (Area.Cookies, ["Cookie", "SameSite"]),
        (Area.Https, ["Https", "Hsts", "Kestrel", "Certificate"]),
        (Area.Authentication, ["Authentication", "Jwt", "Authority", "Audience", "Issuer", "OpenIdConnect", "AzureAd", "ClientSecret"]),
    ];

    public IEnumerable<RedFlag> Detect(FlagFile file, FlagContext context)
    {
        string name = Path.GetFileName(file.Path);
        bool isStartup = name is "Program.cs" or "Startup.cs";
        bool isSettings = name.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        if (!isStartup && !isSettings)
        {
            yield break;
        }

        // Moved lines are not changes.
        List<(DiffLine Line, DiffSide Side, int Number)> changed = file.AddedCode.Where(l => !file.Removed.Any(r => RedFlag.Normalise(r.Text) == RedFlag.Normalise(l.Text))).Select(l => (Line: l, Side: DiffSide.Right, Number: l.NewNumber!.Value))
            .Concat(file.Removed.Where(l => !file.StillAdded(l.Text) && !IsCommentLine(l.Text)).Select(l => (Line: l, Side: DiffSide.Left, Number: l.OldNumber!.Value)))
            .ToList();
        IEnumerable<(Area Area, Func<DiffLine, int> Match)> areas = isStartup ? CodeKeywords.Select(a => (a.Area, Match: (Func<DiffLine, int>)(l => Rank(l.Text, a.Keywords))))
            : SettingKeys.Select(a => (a.Area, Match: (Func<DiffLine, int>)(l => SettingRank(file, l, a.Keys))));
        foreach ((Area area, Func<DiffLine, int> match) in areas)
        {
            List<(DiffLine Line, DiffSide Side, int Number, int Rank)> hits = changed.Select(c => (c.Line, c.Side, c.Number, Rank: match(c.Line))).Where(h => h.Rank >= 0).ToList();
            if (hits.Count == 0)
            {
                continue;
            }

            // The most telling line; head before base on a tie, so a change shows its new value.
            (DiffLine Line, DiffSide Side, int Number, int Rank) best = hits.OrderBy(h => h.Rank).ThenBy(h => h.Side).ThenBy(h => h.Number).First();
            List<int> also = hits.Where(h => h != best).Select(h => h.Number).Distinct().Order().ToList();
            string where = also.Count == 0 ? "" : string.Create(CultureInfo.InvariantCulture, $" (also line{(also.Count == 1 ? "" : "s")} {string.Join(", ", also)})");
            string verb = best.Side == DiffSide.Right ? "changed" : "removed";
            yield return new RedFlag(FlagKind.SecurityConfig, file.Path, best.Side, best.Number, $"{Title(area)} {verb}: {InlineCode(best.Line.Text)}{where}.");
        }
    }

    private static string Title(Area area) => area switch
    {
        Area.Cors => "CORS",
        Area.Cookies => "Cookie options",
        Area.Https => "HTTPS/HSTS",
        _ => "Authentication options",
    };

    private static int Rank(string text, string[] keywords)
    {
        for (int i = 0; i < keywords.Length; i++)
        {
            if (text.Contains(keywords[i], StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>A settings line counts when its own key or an enclosing section's key names the area.</summary>
    private static int SettingRank(FlagFile file, DiffLine line, string[] keys)
    {
        string? text = line.Kind == DiffLineKind.Added ? file.HeadText : file.BaseText;
        int? number = line.Kind == DiffLineKind.Added ? line.NewNumber : line.OldNumber;
        List<string?> path = text is null || number is null ? [JsonKey(line.Text)] : JsonPath(text.Split('\n'), number.Value - 1);
        for (int i = 0; i < keys.Length; i++)
        {
            if (path.Any(k => k is not null && k.Contains(keys[i], StringComparison.OrdinalIgnoreCase)))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>The key on a line and the keys of the sections around it, found by indentation.</summary>
    private static List<string?> JsonPath(string[] lines, int index)
    {
        List<string?> path = new() { JsonKey(lines[index]) };
        int indent = Indent(lines[index]);
        for (int i = index - 1; i >= 0 && indent > 0; i--)
        {
            if (string.IsNullOrWhiteSpace(lines[i]) || Indent(lines[i]) >= indent)
            {
                continue;
            }

            indent = Indent(lines[i]);
            path.Add(JsonKey(lines[i]));
        }

        return path;
    }

    private static int Indent(string line) => line.Length - line.TrimStart().Length;

    private static string? JsonKey(string line) => Key().Match(line) is { Success: true } m ? m.Groups[1].Value : null;

    [GeneratedRegex(@"^\s*""([^""]+)""\s*:")]
    private static partial Regex Key();
}
