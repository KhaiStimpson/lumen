using Lumen.Domain.Display;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Lumen.App.ViewModels;

/// <summary>The About view (Sagaro standard section 5): what this is, which build, and where it lives.</summary>
public sealed class AboutViewModel
{
    public const string ProductName = "Sagaro Review";

    /// <summary>The line from the Sagaro site's product list.</summary>
    public const string Description =
        "Desktop pull-request review that folds what it can prove is mechanical and slices the rest by the page or endpoint it belongs to.";

    public const string RepositoryUrl = "https://github.com/KhaiStimpson/lumen";

    public const string WebsiteUrl = "https://sagaro.stimpson.dev/review";

    public AboutViewModel()
        : this(typeof(AboutViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0")
    {
    }

    /// <summary>From an informational version such as "1.4.0+3f2a9c1d…": the version, and the commit after the plus.</summary>
    public AboutViewModel(string informationalVersion)
    {
        ArgumentNullException.ThrowIfNull(informationalVersion);
        int plus = informationalVersion.IndexOf('+', StringComparison.Ordinal);
        Version = plus < 0 ? informationalVersion : informationalVersion[..plus];
        string commit = plus < 0 ? "" : informationalVersion[(plus + 1)..];
        Commit = CommitSha.Abbreviate(commit);
    }

    public string Version { get; }

    /// <summary>The short commit the build came from; empty when the build didn't record one.</summary>
    public string Commit { get; }

    public string VersionLabel => Commit.Length == 0 ? $"Version {Version}" : $"Version {Version} · {Commit}";

    /// <summary>What "Copy version info" puts on the clipboard.</summary>
    public string VersionInfo =>
        $"{ProductName} {Version}{(Commit.Length == 0 ? "" : $" ({Commit})")} · {RuntimeInformation.OSDescription} · {RuntimeInformation.FrameworkDescription}";
}
