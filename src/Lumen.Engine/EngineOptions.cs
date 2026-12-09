using Lumen.Contracts;

namespace Lumen.Engine;

public sealed record EngineOptions
{
    public string PipeName { get; init; } = EngineEndpoint.DefaultName;

    /// <summary>The desktop client's process; the engine exits when it does.</summary>
    public int? ParentProcessId { get; init; }

    public string DataDirectory { get; init; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lumen");

    /// <summary>How often an open pull request's conversation, checks and threads are re-read while watched.</summary>
    public TimeSpan FollowInterval { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>How long after start the clean-up waits, so it stays clear of the app's first requests.</summary>
    public TimeSpan WorktreeCleanupDelay { get; init; } = TimeSpan.FromSeconds(30);

    public static EngineOptions FromArgs(string[] args)
    {
        EngineOptions options = new();
        for (int i = 0; i < args.Length - 1; i++)
        {
            options = args[i] switch
            {
                "--pipe" => options with { PipeName = args[i + 1] },
                "--parent-pid" when int.TryParse(args[i + 1], out int pid) => options with { ParentProcessId = pid },
                "--data-dir" => options with { DataDirectory = args[i + 1] },
                _ => options,
            };
        }

        return options;
    }
}
