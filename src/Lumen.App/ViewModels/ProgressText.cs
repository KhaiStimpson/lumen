using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>The inbox's progress figures in words, shared by pull requests and local branches.</summary>
public static class ProgressText
{
    public static string Shrink(ReviewProgress progress) => progress.Analysed
        ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{progress.ChangedLines:N0} changed → {progress.ToReadLines:N0} to read")
        : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{progress.ChangedLines:N0} changed");

    public static string Slices(ReviewProgress progress) => progress is { Analysed: true, SlicesTotal: > 0 }
        ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{(progress.SlicesReviewed == progress.SlicesTotal ? "✓ " : "")}{progress.SlicesReviewed} of {progress.SlicesTotal} slices reviewed")
        : "";
}
