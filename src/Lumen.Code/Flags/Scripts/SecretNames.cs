using System.Text.RegularExpressions;

namespace Lumen.Code.Flags.Scripts;

/// <summary>
/// <c>VITE_</c> variables that are named like a secret. Vite builds the ones the code uses into what browsers download.
/// Only the name is looked at, and only the name is ever shown.
/// </summary>
internal static partial class SecretNames
{
    /// <summary>The patterns look a name over from each of its underscores, so a name nobody would write is not read.</summary>
    private const int MaxChars = 200;

    public static bool IsExposed(string name) =>
        name.Length <= MaxChars && name.StartsWith("VITE_", StringComparison.Ordinal) && !IsAboutASecret().IsMatch(name)
        && (Secret().IsMatch(name) || (Key().IsMatch(name) && !IsMeantToBePublic().IsMatch(name)));

    public static string Message(string name) => $"`{name}` is named like a secret, and Vite builds `VITE_` variables into the code browsers download.";

    [GeneratedRegex(@"_(\w*SECRETS?|\w*PASSWORD|PASSWD|PWD|PASSPHRASE|PRIVATE_?KEY|CREDENTIALS?|CONNECTION_?STRING|SERVICE_ROLE(_KEY)?)(_|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Secret();

    [GeneratedRegex(@"_(TOKEN|PAT|API_?KEY|ACCESS_?KEY|SIGNING_?KEY|ENCRYPTION_?KEY|AUTH_?KEY)(_|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Key();

    // These services hand out keys that belong in a page.
    [GeneratedRegex(@"_(PUBLIC|PUBLISHABLE|ANON|FIREBASE|MAPS?|MAPBOX|RECAPTCHA|TURNSTILE|POSTHOG|ANALYTICS|SEARCH)(_|$)", RegexOptions.IgnoreCase)]
    private static partial Regex IsMeantToBePublic();

    /// <summary>"VITE_PASSWORD_RESET_URL", "VITE_ENABLE_PASSWORD_LOGIN".</summary>
    [GeneratedRegex(@"^VITE_(ENABLE|DISABLE|SHOW|HIDE|USE|ALLOW)_|_(URL|URI|ENDPOINT|PATH|ROUTE|HOST|LENGTH|NAME|HEADER|PREFIX|ENABLED|DISABLED|EXPIRY|TTL|TIMEOUT|DAYS|HOURS|MINUTES|SECONDS|ISSUER|AUDIENCE)$", RegexOptions.IgnoreCase)]
    private static partial Regex IsAboutASecret();
}
