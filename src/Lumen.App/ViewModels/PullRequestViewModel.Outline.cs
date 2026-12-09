using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumen.App.Diff;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>
/// The file outline and the "you are here" member: the view reports the head line the reader
/// is on; the outline's current member follows it, and the header's outline button names it.
/// </summary>
public sealed partial class PullRequestViewModel
{
    private int _readingLine;

    /// <summary>The open outline list, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOutlineOpen))]
    public partial FileOutlineViewModel? Outline { get; private set; }

    public bool IsOutlineOpen => Outline is not null;

    /// <summary>The innermost type or member around the reading line, or null outside any.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentMemberLabel))]
    public partial OutlineItem? CurrentMember { get; private set; }

    /// <summary>"InvoiceService › GetInvoicesForPeriodAsync" for the outline button; "Outline" outside any member.</summary>
    public string CurrentMemberLabel
    {
        get
        {
            if (CurrentMember is not { } member || OutlineItems() is not { } items)
            {
                return "Outline";
            }

            IEnumerable<string> chain = items.Where(i => i.Line <= member.Line && i.EndLine >= member.EndLine && i.Depth < member.Depth).OrderBy(i => i.Depth).Select(i => i.Name).Append(member.Name);
            return string.Join(" › ", chain);
        }
    }

    partial void OnCurrentMemberChanged(OutlineItem? value) => Dossier.UpdateDossier();

    /// <summary>The side the shown file's outline is read from: a base-side source view's own, else the head's.</summary>
    internal CodeSide OutlineSide => Source is { Side: LineSide.Left } ? CodeSide.Base : CodeSide.Head;

    /// <summary>The shown file's outline (types and members), or null while it loads or when the file has none.</summary>
    internal Google.Protobuf.Collections.RepeatedField<OutlineItem>? OutlineItems() =>
        ShownPath is { } path && CurrentSymbols.Path == path && CurrentSymbols.For(OutlineSide == CodeSide.Base ? LineSide.Left : LineSide.Right) is { Status: SymbolStatus.Ready } symbols
            ? symbols.Outline
            : null;

    /// <summary>The view says which line (on the outline's side) the reader is on: the caret when it is on screen, else the top line.</summary>
    public void SetReadingLine(int line)
    {
        _readingLine = line;
        UpdateCurrentMember();
    }

    private void UpdateCurrentMember()
    {
        OutlineItem? current = OutlineItems() is { } items && _readingLine > 0
            ? items.Where(i => i.Line <= _readingLine && i.EndLine >= _readingLine).OrderByDescending(i => i.Depth).ThenByDescending(i => i.Line).FirstOrDefault()
            : null;
        if (!Equals(current, CurrentMember))
        {
            CurrentMember = current;
            Outline?.SetCurrent(current);
        }
    }

    /// <summary>Ctrl+F2 (Visual Studio's navigation bar) or the header's outline button: opens or closes the list.</summary>
    [RelayCommand]
    public void ToggleOutline()
    {
        if (Outline is not null)
        {
            CloseOutline();
            return;
        }

        OpenOutline();
    }

    public void OpenOutline()
    {
        if (ShownPath is not { } path)
        {
            return;
        }

        if (OutlineItems() is not { } items)
        {
            FileSymbols? side = CurrentSymbols.Path == path ? CurrentSymbols.For(OutlineSide == CodeSide.Base ? LineSide.Left : LineSide.Right) : null;
            Toast = side is null ? "The outline appears once this file's symbols have loaded." : $"No outline: {Reason(side)}";
            return;
        }

        HideHover();
        CloseCodeLists();
        Outline = new FileOutlineViewModel(path, items, CurrentMember, GoToOutlineEntryAsync, list => { if (Outline == list) { Outline = null; } });
    }

    public void CloseOutline() => Outline = null;

    private Task GoToOutlineEntryAsync(OutlineEntryViewModel entry)
    {
        if (ShownPath is not { } path)
        {
            return Task.CompletedTask;
        }

        OutlineItem item = entry.Item;
        return NavigateToAsync(new SymbolLocation
        {
            Path = path,
            Side = OutlineSide,
            Line = item.Line,
            Column = item.Column,
            Length = item.Length,
            SymbolName = item.Name,
            SymbolKind = item.Kind,
            InChange = !IsSourceView,
        });
    }

    partial void OnCurrentSymbolsChanged(Diff.Symbols.CodeSymbols value)
    {
        UpdateCurrentMember();
        OnPropertyChanged(nameof(CurrentMemberLabel));
        Dossier.RefreshDossierSignature();
        OnLensSymbolsChanged(value);
    }

    private void ResetOutline()
    {
        Outline = null;
        CurrentMember = null;
        _readingLine = 0;
    }
}
