namespace Lumen.App;

public sealed record LaunchOptions
{
    /// <summary>Open this pull request on start (URL or owner/repo#n).</summary>
    public string? PullRequest { get; init; }

    /// <summary>
    /// Open a local clone as a review on start, through the real engine: "C:\srcpp" (its current branch and working
    /// tree against the default base), "C:\srcpp@feature/x" or "C:\srcpp@feature/x..main". Ignored with --pr.
    /// </summary>
    public string? LocalRepository { get; init; }

    /// <summary>Replay a recorded fixture instead of talking to the engine.</summary>
    public string? FixtureDirectory { get; init; }

    /// <summary>
    /// "Light" or "Dark" for the headless tests, which need a fixed theme. Not a command-line flag: users change the
    /// theme only in Settings → Appearance.
    /// </summary>
    public string? Theme { get; init; }

    public bool? ReducedMotion { get; init; }

    /// <summary>Development aid: render the window to PNGs under this directory, then exit.</summary>
    public string? CapturePath { get; init; }

    /// <summary>Comma-separated steps for the capture, e.g. "diff,next,examine,evidence".</summary>
    public string? CaptureScript { get; init; }

    public static LaunchOptions Parse(string[] args)
    {
        LaunchOptions options = new();
        for (int i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            options = args[i] switch
            {
                "--pr" => options with { PullRequest = Next() },
                "--fixture" => options with { FixtureDirectory = Next() },
                "--local-repo" => options with { LocalRepository = Next() },
                "--reduced-motion" => options with { ReducedMotion = true },
                "--capture" => options with { CapturePath = Next() },
                "--capture-script" => options with { CaptureScript = Next() },
                var other when other.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) => options with { PullRequest = other },
                _ => options,
            };
        }

        return options;
    }
}
