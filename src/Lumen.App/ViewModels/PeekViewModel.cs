using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumen.App.Diff;
using Lumen.App.Diff.Symbols;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>
/// Peek definition (Alt+F12): the definition's file in a small read-only editor under the line it was asked from, with
/// a header naming the symbol, its place and whether it is changed in this change.
/// </summary>
public sealed partial class PeekViewModel(PullRequestViewModel owner, SymbolLocation target, LineSide anchorSide, int anchorLine, DiffDocument document, CodeSymbols symbols, int otherDefinitions) : ObservableObject
{
    public const string CardId = "peek:definition";

    public SymbolLocation Target { get; } = target;

    /// <summary>The line of the shown file the card sits under.</summary>
    public LineSide AnchorSide { get; } = anchorSide;

    public int AnchorLine { get; } = anchorLine;

    public DiffDocument Document { get; } = document;

    public CodeSymbols Symbols { get; } = symbols;

    public string Title => Target.SymbolName.Length > 0 ? Target.SymbolName : Target.Path;

    public string PlaceLabel => string.Create(CultureInfo.InvariantCulture, $"{Target.Path}:{Target.Line}");

    public bool IsChanged => Target.OnChangedLine;

    public string ChangeLabel => Target.OnChangedLine ? "Changed in this change" : Target.InChange ? "In a changed file" : "Not part of this change";

    /// <summary>"+1 more definition (F12 to choose)" when there are several.</summary>
    public string OthersLabel => otherDefinitions switch
    {
        0 => "",
        1 => "+1 more definition (F12 to choose)",
        _ => string.Create(CultureInfo.InvariantCulture, $"+{otherDefinitions} more definitions (F12 to choose)"),
    };

    public bool HasOthers => otherDefinitions > 0;

    /// <summary>The document line to show and select in the small editor.</summary>
    public int TargetDocumentLine => Document.DocumentLineFor(Target.Side == CodeSide.Base ? LineSide.Left : LineSide.Right, Target.Line) ?? 1;

    [RelayCommand]
    public Task OpenAsync() => owner.OpenPeekedDefinitionAsync();

    [RelayCommand]
    public void Close() => owner.ClosePeek();
}
