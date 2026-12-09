namespace Lumen.App.Diff;

/// <summary>How find in file matches: Visual Studio's Match case (Alt+C), Match whole word (Alt+W) and Use regular expressions (Alt+E).</summary>
public sealed record SearchOptions(bool MatchCase = false, bool WholeWord = false, bool UseRegex = false);
