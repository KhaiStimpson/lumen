using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;

namespace Lumen.App.Services;

/// <summary>
/// A link that came from GitHub (a pull request, a comment, the details page of a check) and is handed to the system to
/// open. The text is whatever an author or an integration put there, and the system opens files and other programs'
/// links just as readily as web pages, so only a web address is ever handed over.
/// </summary>
public static class WebLink
{
    /// <summary>
    /// The link as a web address (http or https); false for anything else, which is never opened. A link with a user name
    /// ("https://github.com@evil.example/") or with control or text-direction characters reads as one address and goes
    /// to another, so it is refused too.
    /// </summary>
    public static bool TryParse(string? url, [NotNullWhen(true)] out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrEmpty(url) || url.TrimStart().StartsWith('\\') || url.Any(IsHidden))
        {
            return false;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed)
            || (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp)
            || parsed.UserInfo.Length > 0)
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    /// <summary>Opens the link in the browser, when it is a web address and <paramref name="from"/> is in a window.</summary>
    public static async Task OpenAsync(Visual from, string? url)
    {
        if (TryParse(url, out Uri? uri) && TopLevel.GetTopLevel(from)?.Launcher is { } launcher)
        {
            await launcher.LaunchUriAsync(uri).ConfigureAwait(true);
        }
    }

    // C0 and C1 controls, and the bidirectional embeddings, overrides and isolates (U+202A to U+202E, U+2066 to U+2069),
    // which also trip an IndexOutOfRangeException inside Uri.TryCreate (two backslashes then U+202E).
    private static bool IsHidden(char c) => char.IsControl(c) || c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069';
}
