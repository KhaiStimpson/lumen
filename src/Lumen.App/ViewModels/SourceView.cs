using Lumen.App.Diff;
using Lumen.Domain.Display;

namespace Lumen.App.ViewModels;

/// <summary>A file at head (or base) shown read-only in the centre because it is not part of the change.</summary>
public sealed record SourceView(string Path, LineSide Side, string Text)
{
    public string Name => PathNames.FileName(Path);

    public string Directory => PathNames.Directory(Path);
}
