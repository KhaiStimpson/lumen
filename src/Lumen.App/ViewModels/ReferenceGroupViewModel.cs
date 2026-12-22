using Lumen.Domain.Display;
using System.Globalization;

namespace Lumen.App.ViewModels;

/// <summary>A file's results, with whether the file is part of this change in words.</summary>
public sealed class ReferenceGroupViewModel(string path, bool inChange, bool inMetadata, IReadOnlyList<ReferenceRowViewModel> rows)
{
    public string Path { get; } = path;

    public string FileName => Path.Length == 0 ? "Framework or package assemblies" : PathNames.FileName(Path);

    public string Directory => PathNames.Directory(Path);

    public bool InChange { get; } = inChange;

    public bool InMetadata { get; } = inMetadata;

    /// <summary>Said in words, never only by colour.</summary>
    public string ChangeLabel => InMetadata ? "no source" : InChange ? "in this change" : "outside this change";

    public IReadOnlyList<ReferenceRowViewModel> Rows { get; } = rows;

    public string CountLabel => Rows.Count.ToString(CultureInfo.InvariantCulture);
}
