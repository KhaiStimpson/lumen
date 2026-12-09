using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>
/// A feature slice (or Shared, Unlinked, Mechanical only): the code behind one entry point, its files in reading
/// order, its flags and whether every unit in it is marked reviewed.
/// </summary>
public sealed partial class SliceViewModel : ObservableObject
{
    public SliceViewModel(Slice slice, IReadOnlyList<SliceFileViewModel> files, IReadOnlyList<SliceEdgeViewModel> edges)
    {
        Model = slice;
        Files = files;
        Edges = edges;
        PossibleLinks = [.. slice.PossibleLinks.Select(e => new SliceEdgeViewModel(e))];
        PageLinks = [.. slice.PageLinks.Select(e => new SliceEdgeViewModel(e))];
        CodeFiles = [.. files.Where(f => !f.IsTest)];
        TestFiles = [.. files.Where(f => f.IsTest)];
    }

    public Slice Model { get; }

    public string Id => Model.Id;

    public string Title => Model.Title;

    public SliceKind Kind => Model.Kind;

    public bool IsFeature => Kind == SliceKind.Feature;

    public bool IsShared => Kind == SliceKind.Shared;

    public bool IsUnlinked => Kind is SliceKind.UnlinkedUsed or SliceKind.UnlinkedUnused;

    /// <summary>Changed code that belongs together with no changed entry point above it.</summary>
    public bool IsGroup => Kind == SliceKind.Group;

    /// <summary>Docs, build and config, infrastructure, styles, site-wide files, loose tests.</summary>
    public bool IsSupporting => Kind == SliceKind.Supporting;

    public bool IsMechanicalOnly => Kind == SliceKind.MechanicalOnly;

    /// <summary>Every file the change deletes, in one place.</summary>
    public bool IsDeleted => Kind == SliceKind.Deleted;

    public IReadOnlyList<SliceFileViewModel> Files { get; }

    /// <summary>The slice's files that aren't tests, in reading order: the tree under the slice in the list.</summary>
    public IReadOnlyList<SliceFileViewModel> CodeFiles { get; }

    /// <summary>Its tests, read last, under a "Tests · 3" heading.</summary>
    public IReadOnlyList<SliceFileViewModel> TestFiles { get; }

    /// <summary>A "Tests" heading inside the slice: only when it mixes code and tests.</summary>
    public bool HasTestHeading => TestFiles.Count > 0 && CodeFiles.Count > 0;

    public string TestHeading => string.Create(CultureInfo.InvariantCulture, $"Tests · {TestFiles.Count}");

    /// <summary>The one slice gathering every changed test (the "In one Tests slice" setting).</summary>
    public bool IsTestsSlice => Id == SlicesViewModel.TestsSliceId;

    /// <summary>The caption line under the slice's title: for Shared, Unlinked, Deleted, Mechanical only and Tests.</summary>
    public bool ShowsCaption => !IsFeature || IsTestsSlice;

    /// <summary>The slice's files show under it in the list. The open slice expands; clicking it again folds them away.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelectedRow), nameof(IsParentOfSelection))]
    public partial bool IsExpanded { get; set; }

    /// <summary>The open slice with its files showing: one of those files is the selection, so the slice row is only current.</summary>
    public bool IsParentOfSelection => IsCurrent && IsExpanded && !IsMechanicalOnly;

    /// <summary>The open slice when no file under it shows: the slice row itself is the selection.</summary>
    public bool IsSelectedRow => IsCurrent && !IsParentOfSelection;

    /// <summary>Membership edges inside the slice: "Why these files are together".</summary>
    public IReadOnlyList<SliceEdgeViewModel> Edges { get; }

    public IReadOnlyList<SliceEdgeViewModel> PossibleLinks { get; }

    public IReadOnlyList<SliceEdgeViewModel> PageLinks { get; }

    public bool HasPossibleLinks => PossibleLinks.Count > 0;

    public bool HasPageLinks => PageLinks.Count > 0;

    public IReadOnlyList<string> Sections => Model.Sections;

    public bool HasSections => Model.Sections.Count > 0;

    /// <summary>"handlers OnGetAsync, OnPostSaveAsync".</summary>
    public string SectionsLabel => HasSections ? "handlers " + string.Join(", ", Model.Sections) : "";

    /// <summary>" · handlers Page, OnPostSave" after the caption, or nothing.</summary>
    public string SectionsSuffix => HasSections ? " · " + SectionsLabel : "";

    public string SeedPath => Model.SeedPath;

    public string FilesLabel => Files.Count == 1 ? "1 file" : string.Create(CultureInfo.InvariantCulture, $"{Files.Count} files");

    /// <summary>"Order.cs › OrderEditInput.cs › OrderService.cs › …".</summary>
    public string ReadingOrderLabel => string.Join(" › ", Files.Select(f => f.Name));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LinesLabel), nameof(ToReadLabel))]
    public partial int OpenLines { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LinesLabel))]
    public partial int ChangedLines { get; set; }

    public int BoilerplateLines { get; set; }

    public int MechanicalLines { get; set; }

    /// <summary>"412 to read of 1,306", or "88 to read" when nothing folds.</summary>
    public string LinesLabel => IsMechanicalOnly
        ? string.Create(CultureInfo.InvariantCulture, $"{MechanicalLines:N0} lines, all proven")
        : ChangedLines > OpenLines
            ? string.Create(CultureInfo.InvariantCulture, $"{OpenLines:N0} to read of {ChangedLines:N0}")
            : string.Create(CultureInfo.InvariantCulture, $"{OpenLines:N0} to read");

    /// <summary>The slice row's number: lines left to read, or "proven" for a slice that is all mechanical.</summary>
    public string ToReadLabel => IsMechanicalOnly ? "proven" : OpenLines.ToString("N0", CultureInfo.InvariantCulture);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFlags), nameof(FlagLabel), nameof(StateLabel))]
    public partial int FlagCount { get; set; }

    public bool HasFlags => FlagCount > 0;

    public string FlagLabel => FlagCount == 1 ? "1 flag" : string.Create(CultureInfo.InvariantCulture, $"{FlagCount} flags");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateLabel), nameof(StateKind), nameof(ShowsState), nameof(ShortStateLabel))]
    public partial bool IsReviewed { get; set; }

    /// <summary>Some unit was marked, then changed by a push: the mark no longer counts.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateLabel), nameof(StateKind), nameof(ShowsState), nameof(ShortStateLabel))]
    public partial bool ChangedSinceMark { get; set; }

    /// <summary>"✓ Reviewed", "Changed after review", "Not reviewed".</summary>
    public string StateLabel => IsReviewed ? "✓ Reviewed" : ChangedSinceMark ? "Changed after review" : "Not reviewed";

    /// <summary>The slice row writes its state only when it is not the default "Not reviewed".</summary>
    public bool ShowsState => IsReviewed || ChangedSinceMark;

    /// <summary>"✓ Reviewed" or "Changed": the state as it fits on the slice row.</summary>
    public string ShortStateLabel => IsReviewed ? "✓ Reviewed" : ChangedSinceMark ? "Changed" : "";

    /// <summary>"reviewed", "changed" or "open", for styling.</summary>
    public string StateKind => IsReviewed ? "reviewed" : ChangedSinceMark ? "changed" : "open";

    /// <summary>The shared groups this slice uses, by title: their files are read once, there.</summary>
    public IReadOnlyList<string> UsesTitles { get; set; } = [];

    public bool HasUses => UsesTitles.Count > 0;

    /// <summary>" · also uses OrderService and 5 more, AjaxResults (shared, read once)" after the caption, or nothing.</summary>
    public string UsesSuffix => HasUses ? $" · also uses {string.Join(", ", UsesTitles)} (shared, read once)" : "";

    /// <summary>The line under the title: what the slicer says about the slice, else how its kind fails to connect.</summary>
    public string Caption => Model.Caption.Length > 0 ? Model.Caption : Kind switch
    {
        SliceKind.Shared => "used by two or more slices",
        SliceKind.Group => "no changed page or endpoint reaches it",
        SliceKind.Supporting => "not code the slicer links",
        SliceKind.UnlinkedUsed => "used only by code outside this change",
        SliceKind.UnlinkedUnused => "nothing in this change uses it",
        SliceKind.MechanicalOnly => "renames, moves, formatting, imports, generated",
        SliceKind.Deleted => "removed in this change",
        _ when IsTestsSlice => "every changed test, each saying what it tests",
        _ => Model.SeedPath,
    };

    /// <summary>The units (file paths, or path::member) whose marks decide whether this slice is reviewed.</summary>
    public List<string> Units { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelectedRow), nameof(IsParentOfSelection))]
    public partial bool IsCurrent { get; set; }

    /// <summary>Since-my-last-look: lines in the range diff for this slice.</summary>
    [ObservableProperty]
    public partial int SinceLines { get; set; }
}
