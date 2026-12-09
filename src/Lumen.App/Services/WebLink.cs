using System.Diagnostics.CodeAnalysis;

namespace Lumen.App.Services;

/// <summary>
/// A link that came from GitHub (a pull request, a comment, the details page of a check) and is handed to the system to
/// open. The text is whatever an author or an integration put there, and the system opens files and other programs'
/// links just as readily as web pages, so only a web address is ever handed over.
/// </summary>
public static class WebLink
{
    /// <summary>The link as a web address (http or https); false for anything else, which is never opened.</summary>
    public static bool TryParse(string? url, [NotNullWhen(true)] out Uri? uri)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed) && (parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp))
        {
            uri = parsed;
            return true;
        }

        uri = null;
        return false;
    }
}
