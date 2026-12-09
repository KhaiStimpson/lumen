using System.Globalization;

namespace Lumen.App.ViewModels;

/// <summary>A file of the Since review diff, with the threads pinned in it.</summary>
public sealed class SinceFileViewModel(string path, int additions, int deletions, IReadOnlyList<SinceRowViewModel> rows)
{
    public string Path { get; } = path;

    public IReadOnlyList<SinceRowViewModel> Rows { get; } = rows;

    public string StatsLabel => string.Create(CultureInfo.InvariantCulture, $"+{additions} −{deletions} since review");
}
