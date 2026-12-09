using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>
/// A member lens: the quiet line above a changed type or member, "N references, M outside
/// this change". Its row is reserved as soon as the file's outline says the member is changed; the counts fill in
/// when <c>GetMemberLenses</c> answers, without moving the code.
/// </summary>
public sealed partial class MemberLensViewModel(string path, OutlineItem member, bool displaced, int indentColumns, Func<MemberLensViewModel, Task> open) : ObservableObject
{
    public const string CardPrefix = "lens:";

    public string Id { get; } = string.Create(CultureInfo.InvariantCulture, $"{CardPrefix}{path}:{member.Line}:{member.Column}");

    public string Path { get; } = path;

    public OutlineItem Member { get; } = member;

    /// <summary>
    /// The lens stands above the first line of the member the diff shows, not its declaration (only the body changed):
    /// it then names the member.
    /// </summary>
    public bool IsDisplaced { get; } = displaced;

    public string MemberLabel => IsDisplaced ? $"{Member.Name} · " : "";

    /// <summary>The declaration's indentation, in columns, so the lens lines up with the code under it.</summary>
    public int IndentColumns { get; } = indentColumns;

    /// <summary>"3 references, 1 outside this change"; "…" until the counts arrive.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tip))]
    public partial string Text { get; private set; } = "references…";

    [ObservableProperty]
    public partial bool IsLoaded { get; private set; }

    /// <summary>Some of the references are outside this change (written in words; the weight only repeats it).</summary>
    [ObservableProperty]
    public partial bool HasOutside { get; private set; }

    public string Tip => $"{Member.Detail}: {Text}. Click (or Alt+2 with the caret in it) to list them.";

    public void Apply(MemberLens? lens)
    {
        IsLoaded = true;
        if (lens is null)
        {
            Text = "references unknown";
            return;
        }

        HasOutside = lens.OutsideChange > 0;
        Text = lens.References == 0 && lens.OutsideChange == 0
            ? "0 references"
            : string.Create(CultureInfo.InvariantCulture, $"{lens.References} {(lens.References == 1 ? "reference" : "references")}, {lens.OutsideChange} outside this change");
    }

    public void Fail(string reason)
    {
        IsLoaded = true;
        Text = reason;
    }

    [RelayCommand]
    public Task OpenAsync() => open(this);
}
