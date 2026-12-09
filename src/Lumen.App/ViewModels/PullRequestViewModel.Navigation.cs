// Extending:
//
// - Go somewhere: NavigateToAsync(SymbolLocation) does everything a jump needs: records history (Alt+Left comes back),
//   opens a changed file the normal way (its slice and reading order stay coherent) or a read-only source view for a
//   file outside the change, makes the line visible (full file when the changes view doesn't show it), notes a
//   definition on a changed line, and asks the view to reveal and select the name. A references panel, go to
//   implementation or Ctrl+T calls it with any SymbolLocation from the engine.
// - Ask about the code under the reader: CurrentSymbolRequest() gives the SymbolAtRequest for the caret (or, with
//   preferPointer, the last pointer position); SymbolRequestAt(path, position) builds one for any file position.
// - The code menu (right-click, Menu key, Shift+F10): add commands to CodeMenuExtensions (Find all references,
//   Go to implementation, Callers…). Each gets the SymbolAtRequest the menu was opened on; they show under a rule,
//   after this part's own commands, with their shortcut.
// - Keys: MainWindow.OnNavigationKey routes F12, Alt+F12, Alt+Left / Alt+Right, Ctrl+K Ctrl+I and the menu keys here.

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Grpc.Core;
using Lumen.App.Diff;
using Lumen.App.Diff.Symbols;
using Lumen.App.Services;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>Reveal and select a name in the shown file (side, 1-based line, 0-based column and length).</summary>
public sealed record SymbolReveal(LineSide Side, int Line, int Column, int Length);

/// <summary>A command another part adds to the code menu; it runs on the position the menu was opened on.</summary>
public sealed record CodeMenuExtension(string Title, string Shortcut, Func<SymbolAtRequest, Task> Run);

/// <summary>
/// Navigation: go to definition, where a definition opens (a changed file's diff or a
/// read-only source view), back and forward, peek, hover and the code menu.
/// </summary>
public sealed partial class PullRequestViewModel
{
    private bool _replaying;
    private CancellationTokenSource? _hoverLoad;

    // Positions ------------------------------------------------------------------------------------------

    /// <summary>The view tells the view model where the caret (or the pointer, when asked) is, as a <see cref="SymbolPointer"/>.</summary>
    public Func<bool, SymbolPointer?>? CodePositionProvider { get; set; }

    /// <summary>The view tells the view model where the reader is now (file, line, scroll), for history.</summary>
    public Func<NavigationPlace?>? CurrentPlaceProvider { get; set; }

    /// <summary>The engine request for a file position (head = <see cref="CodeSide.Head"/>, base = <see cref="CodeSide.Base"/>).</summary>
    public SymbolAtRequest SymbolRequestAt(string path, FilePosition position) => new()
    {
        PullRequest = Ref,
        Path = path,
        Side = position.Side == LineSide.Left ? CodeSide.Base : CodeSide.Head,
        Line = position.Line,
        Column = position.Column,
    };

    /// <summary>The request for the symbol at the caret (or the last pointer position), or null when neither is on code.</summary>
    public SymbolAtRequest? CurrentSymbolRequest(bool preferPointer = false) =>
        CodePositionProvider?.Invoke(preferPointer) is { } at ? SymbolRequestAt(at.Path, at.Position) : null;

    // Source view: a file outside the change ------------------------------------------------------------

    /// <summary>A file outside the change shown read-only in the centre, or null when a changed file is shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSourceView), nameof(ShowsSplit), nameof(ShowsDiffHeader), nameof(AllowsComments), nameof(IsWordWrapApplied), nameof(SourceBanner), nameof(SourcePill), nameof(UnifiedNumberSide))]
    public partial SourceView? Source { get; private set; }

    public bool IsSourceView => Source is not null;

    /// <summary>The split view applies to diffs; a source view is always one column.</summary>
    public bool ShowsSplit => IsSplitView && !IsSourceView;

    public bool ShowsDiffHeader => !IsSourceView;

    /// <summary>A source view has one line number per line (head); a diff shows base and head.</summary>
    public LineSide? UnifiedNumberSide => IsSourceView ? LineSide.Right : null;

    /// <summary>The gutter's "+" and comment keys: only on a changed file's diff.</summary>
    public bool AllowsComments => !IsSourceView;

    /// <summary>The source view's pill: which side it is, in words.</summary>
    public string SourcePill => Source is { Side: LineSide.Left } ? "Base · not part of this change" : "Not part of this change";

    public string SourceBanner => Source is { Side: LineSide.Left } ? "The base side · read-only, as the file was at the merge-base, before this change" : "Not part of this change · read-only, at the head";

    /// <summary>Opens a file at head (or base) as a read-only source view. False, with a toast, when it can't be read.</summary>
    public async Task<bool> OpenSourceAsync(string path, LineSide side = LineSide.Right)
    {
        if (Source is { } shown && shown.Path == path && shown.Side == side)
        {
            return true;
        }

        SourceFile file;
        try
        {
            file = await _source.GetSourceFileAsync(Ref, path, _lifetime.Token, fromBase: side == LineSide.Left).ConfigureAwait(true);
        }
        catch (RpcException ex) when (ex.StatusCode != StatusCode.Cancelled)
        {
            Toast = $"Couldn't open {path}: {ex.Status.Detail}";
            return false;
        }

        if (!file.Exists)
        {
            Toast = $"Couldn't open {path}: it isn't in the {(side == LineSide.Left ? "base" : "head")} checkout.";
            return false;
        }

        ++_diffVersion;
        ShowTab(PullRequestTab.Files);
        DefinitionNote = null;
        Source = new SourceView(path, side, file.Text);
        RebuildCurrentDiff();
        _ = LoadSymbolsAsync(path);
        return true;
    }

    /// <summary>The source view as a document: every line, no hunks, nothing to comment on.</summary>
    private DiffDocument? SourceDocument() =>
        Source is { } source ? DiffDocument.Build(new FileDiff { Path = source.Path }, PeekAnchors(source.Path), source.Text) : null;

    /// <summary>Back to the change: the selected file's diff again.</summary>
    [RelayCommand]
    public async Task CloseSourceAsync()
    {
        if (Source is null)
        {
            return;
        }

        if (History.CanGoBack)
        {
            await GoBackAsync().ConfigureAwait(true);
            return;
        }

        Source = null;
        if (SelectedFile is { } file)
        {
            await SelectFileAsync(file).ConfigureAwait(true);
        }
    }

    // Where a definition opens ---------------------------------------------------------------------------

    /// <summary>"GetInvoicesForPeriodAsync is changed in this change (line 28)." after landing on such a definition; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDefinitionNote))]
    public partial string? DefinitionNote { get; private set; }

    public bool HasDefinitionNote => DefinitionNote is not null;

    /// <summary>Asks the view to reveal and select a name once the file is laid out.</summary>
    public event EventHandler<SymbolReveal>? SymbolRevealRequested;

    /// <summary>
    /// Goes to a location (the entry point for every jump; see the note at the top of this file). A file in the change
    /// opens as a diff, anything else as a read-only source view; a metadata location says where it lives instead.
    /// </summary>
    /// <param name="recordHistory">False when the reader is stepping onto the place they are already at (a result opened again).</param>
    public async Task<bool> NavigateToAsync(SymbolLocation location, string? note = null, bool recordHistory = true)
    {
        HideHover();
        CloseCodeLists();
        if (location.Path.Length == 0 || location.Line < 1)
        {
            Toast = $"{Describe(location.SymbolName)} has no source in this repository.";
            return false;
        }

        if (recordHistory)
        {
            RecordJump();
        }

        LineSide side = location.Side == CodeSide.Base ? LineSide.Left : LineSide.Right;
        _replaying = true;
        try
        {
            FileEntryViewModel? file = Files.FirstOrDefault(f => f.Path == location.Path) ?? ScopeFiles.FirstOrDefault(f => f.Path == location.Path);
            if (file is not null)
            {
                if (SelectedFile?.Path != file.Path || IsSourceView)
                {
                    ShowTab(PullRequestTab.Files);
                    await SelectFileAsync(file).ConfigureAwait(true);
                }

                // Outside the hunks: the full file has every head line.
                if (CurrentDiff is { } diff && !diff.Shows(side, location.Line) && side == LineSide.Right && !ShowFullFile && ScopeEndsAtHead)
                {
                    ShowFullFile = true;
                    await FullFileLoad.ConfigureAwait(true);
                }
            }
            else if (!await OpenSourceAsync(location.Path, side).ConfigureAwait(true))
            {
                return false;
            }
        }
        finally
        {
            _replaying = false;
        }

        DefinitionNote = note ?? (location.OnChangedLine
            ? string.Create(CultureInfo.InvariantCulture, $"{Describe(location.SymbolName)} is changed in this change (line {location.Line}).")
            : null);
        SymbolRevealRequested?.Invoke(this, new SymbolReveal(side, location.Line, location.Column, location.Length));
        return true;
    }

    private static string Describe(string name) => name.Length > 0 ? name : "This symbol";

    // Go to definition (F12, Ctrl+click) ------------------------------------------------------------------

    /// <summary>Several definitions (partial types, ambiguous calls) to choose from, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCodeListOpen))]
    public partial CodeListViewModel? DefinitionPicker { get; private set; }

    /// <summary>Where the picker (or the menu) stands: the name it was opened from, relative to the editor that raised it.</summary>
    public SymbolPointer? CodeListAnchor { get; private set; }

    /// <summary>F12: go to the definition of the symbol at the caret.</summary>
    [RelayCommand]
    public Task GoToDefinitionAtCaretAsync() =>
        CodePositionProvider?.Invoke(false) is { } at ? GoToDefinitionAsync(at) : NothingHere();

    /// <summary>Ctrl+click or F12 on a position: one definition opens, several open a picker, a framework symbol says where it lives.</summary>
    public async Task GoToDefinitionAsync(SymbolPointer at)
    {
        IReadOnlyList<SymbolLocation>? resolved = await ResolveDefinitionsAsync(at).ConfigureAwait(true);
        if (resolved is not { } definitions)
        {
            return;
        }

        if (definitions.Count > 1)
        {
            OpenDefinitionPicker(at, definitions);
            return;
        }

        await NavigateToAsync(definitions[0], at.Span?.Kind == NavigationKind.Link ? LinkNote(at.Span) : null).ConfigureAwait(true);
    }

    /// <summary>
    /// The definitions of what is at a position: the engine's answer (it knows about partial parts and ambiguous calls),
    /// else the navigable span's own target. Null (with the reason written in a toast) when there is nowhere to go.
    /// </summary>
    private async Task<IReadOnlyList<SymbolLocation>?> ResolveDefinitionsAsync(SymbolPointer at)
    {
        HideHover();
        NavigableSpan? span = at.Span;
        if (span?.Kind == NavigationKind.Metadata)
        {
            Toast = MetadataMessage(span.Reason, span.Assembly);
            return null;
        }

        // A link (a partial, a script, a page) is not a symbol: the engine lists every target (a view component's class
        // and view, each page a partial's form can post to); the span's own target is the fallback.
        SymbolDefinitions reply;
        try
        {
            reply = await _source.GetDefinitionAsync(SymbolRequestAt(at.Path, at.Position), _lifetime.Token).ConfigureAwait(true);
        }
        catch (RpcException ex) when (ex.StatusCode != StatusCode.Cancelled)
        {
            reply = new SymbolDefinitions { Status = SymbolStatus.NotAvailable, StatusMessage = $"Couldn't ask the engine: {ex.Status.Detail}" };
        }
        catch (EngineUnavailableException ex)
        {
            reply = new SymbolDefinitions { Status = SymbolStatus.NotAvailable, StatusMessage = ex.Message };
        }

        if (reply.Status != SymbolStatus.Ready || reply.Definitions.Count == 0)
        {
            if (span is { Target: { } target })
            {
                return [target];
            }

            Toast = reply.Status == SymbolStatus.NoSymbol || reply.StatusMessage.Length == 0 ? "Nothing to go to here." : reply.StatusMessage;
            return null;
        }

        List<SymbolLocation> inSource = reply.Definitions.Where(d => !d.InMetadata && d.Location is { Path.Length: > 0 }).Select(d => d.Location).ToList();
        if (inSource.Count == 0)
        {
            SymbolDefinition metadata = reply.Definitions[0];
            Toast = MetadataMessage(metadata.Location?.SymbolName ?? span?.Reason ?? "", metadata.Assembly);
            return null;
        }

        return inSource;
    }

    /// <summary>"ILogger&lt;TCategoryName&gt; is in Microsoft.Extensions.Logging.Abstractions 10.0.0.0: a framework or package assembly, so there's no source to open."</summary>
    internal static string MetadataMessage(string name, string assembly) =>
        assembly.Length > 0
            ? $"{Describe(name)} is in {assembly}: a framework or package assembly, so there's no source to open."
            : $"{Describe(name)} comes from a framework or package assembly, so there's no source to open.";

    private static string LinkNote(NavigableSpan span) => span.Reason.Length > 0 ? span.Reason : "Followed a link.";

    private void OpenDefinitionPicker(SymbolPointer at, IReadOnlyList<SymbolLocation> definitions)
    {
        CloseCodeLists();
        CodeListAnchor = at;
        IEnumerable<CodeListItem> items = definitions.Select(d => new CodeListItem(
            string.Create(CultureInfo.InvariantCulture, $"{FileOf(d.Path)}:{d.Line}"),
            d.LineText.Trim(),
            "",
            isEnabled: true,
            () => NavigateToAsync(d))
        {
            Tag = d.OnChangedLine ? "changed in this change" : d.InChange ? "in a changed file" : "",
        });
        DefinitionPicker = new CodeListViewModel(
            string.Create(CultureInfo.InvariantCulture, $"{definitions.Count} definitions of {Describe(definitions[0].SymbolName)}"),
            items,
            list => { if (DefinitionPicker == list) { DefinitionPicker = null; } });
    }

    private static string FileOf(string path) => path[(path.LastIndexOf('/') + 1)..];

    private Task NothingHere()
    {
        Toast = "Put the caret on a name first.";
        return Task.CompletedTask;
    }

    // Back and forward (Alt+Left / Alt+Right, mouse buttons, toolbar arrows) ----------------------------

    public NavigationHistory History { get; } = new();

    /// <summary>Asks the view to put the reader back exactly where a place says (file already shown).</summary>
    public event EventHandler<NavigationPlace>? PlaceRestoreRequested;

    internal void RequestPlaceRestore(NavigationPlace place) => PlaceRestoreRequested?.Invoke(this, place);

    public bool CanGoBack => History.CanGoBack;

    public bool CanGoForward => History.CanGoForward;

    public string BackTip => History.BackTarget is { } back ? $"Back to {back.Label} (Alt+Left)" : "Back (Alt+Left): nothing yet";

    public string ForwardTip => History.ForwardTarget is { } forward ? $"Forward to {forward.Label} (Alt+Right)" : "Forward (Alt+Right): nothing yet";

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        OnPropertyChanged(nameof(BackTip));
        OnPropertyChanged(nameof(ForwardTip));
        GoBackCommand.NotifyCanExecuteChanged();
        GoForwardCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Where the reader is: from the view when it can say, else the top of the shown file.</summary>
    public NavigationPlace? CurrentPlace() =>
        CurrentPlaceProvider?.Invoke()
        ?? (ShownPath is { } path ? new NavigationPlace(path, IsSourceView, LineSide.Right, 0, 0, 0, ShowFullFile, 0) : null);

    /// <summary>Remembers the current place before a jump (go to definition, peek's Open, go to line, another file).</summary>
    internal void RecordJump()
    {
        if (!_replaying && CurrentPlace() is { } here)
        {
            History.Record(here);
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    public Task GoBackAsync() => StepHistoryAsync(back: true);

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    public Task GoForwardAsync() => StepHistoryAsync(back: false);

    private async Task StepHistoryAsync(bool back)
    {
        NavigationPlace? here = CurrentPlace();
        NavigationPlace? place = back ? History.GoBack(here) : History.GoForward(here);
        if (place is null)
        {
            return;
        }

        HideHover();
        CloseCodeLists();
        ClosePeek();
        _replaying = true;
        try
        {
            if (place.IsSource)
            {
                if (!await OpenSourceAsync(place.Path).ConfigureAwait(true))
                {
                    return;
                }
            }
            else if ((Files.FirstOrDefault(f => f.Path == place.Path) ?? ScopeFiles.FirstOrDefault(f => f.Path == place.Path)) is { } file)
            {
                ShowTab(PullRequestTab.Files);
                if (SelectedFile?.Path != file.Path || IsSourceView)
                {
                    // The full-file choice comes back first, so the file opens the way it was read.
                    if (ShowFullFile != place.FullFile)
                    {
                        ShowFullFile = place.FullFile;
                    }

                    await SelectFileAsync(file).ConfigureAwait(true);
                }
                else if (ShowFullFile != place.FullFile)
                {
                    ShowFullFile = place.FullFile;
                    await FullFileLoad.ConfigureAwait(true);
                }
            }
            else
            {
                return;
            }
        }
        finally
        {
            _replaying = false;
        }

        DefinitionNote = null;
        PlaceRestoreRequested?.Invoke(this, place);
    }

    // Peek definition (Alt+F12) ---------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPeekOpen))]
    public partial PeekViewModel? Peek { get; private set; }

    public bool IsPeekOpen => Peek is not null;

    /// <summary>The peek card's anchor, for the document builder.</summary>
    private IEnumerable<CardAnchor> PeekAnchors(string path) =>
        Peek is { } peek && ShownPath == path ? [new CardAnchor(PeekViewModel.CardId, peek.AnchorSide, peek.AnchorLine)] : [];

    [RelayCommand]
    public Task PeekDefinitionAtCaretAsync() =>
        CodePositionProvider?.Invoke(false) is { } at ? PeekDefinitionAsync(at) : NothingHere();

    /// <summary>Opens the definition in an inline card under the line, in unified and split views alike.</summary>
    public async Task PeekDefinitionAsync(SymbolPointer at)
    {
        IReadOnlyList<SymbolLocation>? resolved = await ResolveDefinitionsAsync(at).ConfigureAwait(true);
        if (resolved is not { } definitions)
        {
            return;
        }

        await PeekAtAsync(definitions[0], at, definitions.Count - 1).ConfigureAwait(true);
    }

    /// <summary>Shows <paramref name="target"/> in the peek card under the line <paramref name="at"/> is on.</summary>
    internal async Task<bool> PeekAtAsync(SymbolLocation target, SymbolPointer at, int others)
    {
        DiffDocument? document = await PeekDocumentAsync(target).ConfigureAwait(true);
        if (document is null)
        {
            Toast = $"Couldn't read {target.Path} to peek at it.";
            return false;
        }

        FileSymbols symbols = await GetFileSymbolsAsync(target.Path, target.Side, _lifetime.Token).ConfigureAwait(true);
        CodeSymbols codeSymbols = target.Side == CodeSide.Base ? new CodeSymbols(target.Path, null, symbols) : new CodeSymbols(target.Path, symbols, null);
        Peek = new PeekViewModel(this, target, at.Position.Side, at.Position.Line, document, codeSymbols, others);
        RebuildCurrentDiff();
        return true;
    }

    /// <summary>The definition's file: its diff in the full file when it is part of the change, else its text.</summary>
    private async Task<DiffDocument?> PeekDocumentAsync(SymbolLocation target)
    {
        LineSide side = target.Side == CodeSide.Base ? LineSide.Left : LineSide.Right;
        SourceFile text;
        try
        {
            text = await _source.GetSourceFileAsync(Ref, target.Path, _lifetime.Token, fromBase: side == LineSide.Left).ConfigureAwait(true);
        }
        catch (RpcException ex) when (ex.StatusCode != StatusCode.Cancelled)
        {
            return null;
        }

        if (!text.Exists)
        {
            return null;
        }

        if (side == LineSide.Right && Files.Any(f => f.Path == target.Path))
        {
            string key = DiffKey(target.Path);
            if (!_diffCache.TryGetValue(key, out FileDiff? diff))
            {
                try
                {
                    diff = await _source.GetFileDiffAsync(new GetFileDiffRequest { PullRequest = Ref, Path = target.Path, IgnoreWhitespace = IgnoreWhitespace }, _lifetime.Token).ConfigureAwait(true);
                    _diffCache[key] = diff;
                }
                catch (RpcException)
                {
                    diff = new FileDiff { Path = target.Path };
                }
            }

            DiffDocument document = DiffDocument.Build(diff, Array.Empty<CardAnchor>(), text.Text);
            if (document.IsFullFile)
            {
                return document;
            }
        }

        return DiffDocument.Build(new FileDiff { Path = target.Path }, Array.Empty<CardAnchor>(), text.Text);
    }

    /// <summary>Peek's Open (Enter): goes to the peeked definition the way F12 would.</summary>
    [RelayCommand]
    public async Task OpenPeekedDefinitionAsync()
    {
        if (Peek is not { } peek)
        {
            return;
        }

        ClosePeek();
        await NavigateToAsync(peek.Target).ConfigureAwait(true);
    }

    [RelayCommand]
    public void ClosePeek()
    {
        if (Peek is null)
        {
            return;
        }

        Peek = null;
        RebuildCurrentDiff();
    }

    // Hover (resting pointer, Ctrl+K Ctrl+I) ---------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHoverOpen))]
    public partial HoverCardViewModel? Hover { get; private set; }

    public bool IsHoverOpen => Hover is not null;

    /// <summary>Ctrl+K, Ctrl+I: the hover card for the symbol at the caret.</summary>
    [RelayCommand]
    public Task ShowHoverAtCaretAsync() =>
        CodePositionProvider?.Invoke(false) is { } at ? ShowHoverAsync(at, quiet: false) : NothingHere();

    /// <summary>Asks the engine about a position and shows its card. A resting pointer stays quiet when there is no answer.</summary>
    public async Task ShowHoverAsync(SymbolPointer at, bool quiet = true)
    {
#pragma warning disable CA1849 // Cancel (not CancelAsync) on purpose: the cancellation callbacks run now, on this thread, before the next load starts.
        _hoverLoad?.Cancel();
#pragma warning restore CA1849
        _hoverLoad = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        CancellationToken token = _hoverLoad.Token;
        SymbolHover hover;
        try
        {
            hover = await _source.GetHoverAsync(SymbolRequestAt(at.Path, at.Position), token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (RpcException ex)
        {
            if (!quiet && ex.StatusCode != StatusCode.Cancelled)
            {
                Toast = $"Couldn't ask the engine: {ex.Status.Detail}";
            }

            return;
        }

        if (token.IsCancellationRequested)
        {
            return;
        }

        if (hover.Status != SymbolStatus.Ready || hover.Signature.Length == 0)
        {
            Hover = null;
            if (!quiet)
            {
                Toast = hover.Status == SymbolStatus.NoSymbol || hover.StatusMessage.Length == 0 ? "Nothing to describe here." : hover.StatusMessage;
            }

            return;
        }

        Hover = new HoverCardViewModel(hover, at);
    }

    public void HideHover()
    {
        _hoverLoad?.Cancel();
        Hover = null;
    }

    // The code menu (right-click, Menu key, Shift+F10) --------------------------------------------------

    /// <summary>
    /// Commands the next part adds to the code menu (Find all references, Go to implementation, Callers). They show
    /// under a rule after go to / peek / copy / go to line, run on the position the menu was opened on, and are
    /// disabled off code.
    /// </summary>
    public List<CodeMenuExtension> CodeMenuExtensions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCodeListOpen))]
    public partial CodeListViewModel? CodeMenu { get; private set; }

    public bool IsCodeListOpen => CodeMenu is not null || DefinitionPicker is not null;

    /// <summary>The open list (menu or picker), for the keys.</summary>
    public CodeListViewModel? OpenCodeList => CodeMenu ?? DefinitionPicker;

    /// <summary>The view copies the selection (the editor owns the clipboard).</summary>
    public event EventHandler? CopyRequested;

    /// <summary>Opens the code menu for a position (null off code) standing by <paramref name="anchor"/>.</summary>
    public void OpenCodeMenu(SymbolPointer? at, SymbolPointer anchor)
    {
        CloseCodeLists();
        HideHover();
        CodeListAnchor = anchor;
        bool onCode = at is not null;
        SymbolAtRequest? request = at is null ? null : SymbolRequestAt(at.Path, at.Position);
        List<CodeListItem> items = new()
        {
            new("Go to definition", "", "F12", onCode, () => at is null ? Task.CompletedTask : GoToDefinitionAsync(at)),
            new("Peek definition", "", "Alt+F12", onCode, () => at is null ? Task.CompletedTask : PeekDefinitionAsync(at)),
            new("Quick info", "", "Ctrl+K, Ctrl+I", onCode, () => at is null ? Task.CompletedTask : ShowHoverAsync(at, quiet: false)),
            new("Copy", "", "Ctrl+C", isEnabled: true, () =>
            {
                CopyRequested?.Invoke(this, EventArgs.Empty);
                return Task.CompletedTask;
            }) { SeparatorBefore = true },
            new("Go to line…", "", "Ctrl+G", isEnabled: true, () =>
            {
                OpenGoToLine();
                return Task.CompletedTask;
            }),
        };
        bool first = true;
        foreach (CodeMenuExtension extension in CodeMenuExtensions)
        {
            items.Add(new CodeListItem(extension.Title, "", extension.Shortcut, request is not null, () => request is null ? Task.CompletedTask : extension.Run(request))
            {
                SeparatorBefore = first,
            });
            first = false;
        }

        CodeMenu = new CodeListViewModel("", items, list => { if (CodeMenu == list) { CodeMenu = null; } });
    }

    /// <summary>Closes the menu and the definition picker.</summary>
    public void CloseCodeLists()
    {
        CodeMenu = null;
        DefinitionPicker = null;
    }

    /// <summary>Esc: closes the topmost navigation surface (menu or picker, hover, peek, the outline, then the results panel). True when it closed something.</summary>
    public bool CloseNavigationSurface()
    {
        if (IsCodeListOpen)
        {
            CloseCodeLists();
            return true;
        }

        if (Hover is not null)
        {
            HideHover();
            return true;
        }

        if (Peek is not null)
        {
            ClosePeek();
            return true;
        }

        if (IsOutlineOpen)
        {
            CloseOutline();
            return true;
        }

        // The find and go-to-line bars close before the panel under them.
        if (References is not null && !Find.IsFindOpen && !IsGoToLineOpen)
        {
            CloseReferencesPanel();
            return true;
        }

        return false;
    }

    private void ResetNavigation()
    {
        HideHover();
        CloseCodeLists();
        Peek = null;
        Source = null;
        DefinitionNote = null;
        History.Clear();
        ResetReferences();
        ResetOutline();
        ResetLenses();
        _memberChecks.Clear();
        Dossier.Reset();
    }
}
