using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Grpc.Core;
using Lumen.App.Services;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>
/// References and structure: Find all references (Shift+F12) into the results panel, Go to
/// implementation (Ctrl+F12), Callers (Ctrl+K, Ctrl+T) and Bases (Alt+Home), which go straight to a single answer and
/// list several, and F8 / Shift+F8 through the results from anywhere.
/// </summary>
public sealed partial class PullRequestViewModel
{
    /// <summary>The results panel, or null when it is closed. A new search replaces it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReferencesOpen))]
    public partial ReferencesViewModel? References { get; private set; }

    public bool IsReferencesOpen => References is not null;

    /// <summary>The panel asks the view to put the keyboard in its list (after Shift+F12, or a search opening it).</summary>
    public event EventHandler? ReferencesFocusRequested;

    /// <summary>Registers the references commands in the code menu (called once, from the constructor).</summary>
    private void InitialiseReferences()
    {
        CodeMenuExtensions.Add(new CodeMenuExtension("Find all references", "Shift+F12", r => FindUsagesAsync(r, UsageSearch.References)));
        CodeMenuExtensions.Add(new CodeMenuExtension("Go to implementation", "Ctrl+F12", r => FindUsagesAsync(r, UsageSearch.Implementations)));
        CodeMenuExtensions.Add(new CodeMenuExtension("Find callers", "Ctrl+K, Ctrl+T", r => FindUsagesAsync(r, UsageSearch.Callers)));
        CodeMenuExtensions.Add(new CodeMenuExtension("Go to base", "Alt+Home", r => FindUsagesAsync(r, UsageSearch.Bases)));
    }

    /// <summary>Shift+F12 at the caret.</summary>
    [RelayCommand]
    public Task FindAllReferencesAtCaretAsync() => SearchAtCaretAsync(UsageSearch.References);

    /// <summary>Ctrl+F12 at the caret.</summary>
    [RelayCommand]
    public Task GoToImplementationAtCaretAsync() => SearchAtCaretAsync(UsageSearch.Implementations);

    /// <summary>Ctrl+K, Ctrl+T at the caret.</summary>
    [RelayCommand]
    public Task FindCallersAtCaretAsync() => SearchAtCaretAsync(UsageSearch.Callers);

    /// <summary>Alt+Home at the caret.</summary>
    [RelayCommand]
    public Task GoToBaseAtCaretAsync() => SearchAtCaretAsync(UsageSearch.Bases);

    private Task SearchAtCaretAsync(UsageSearch search) =>
        CurrentSymbolRequest() is { } request ? FindUsagesAsync(request, search) : NothingHere();

    /// <summary>Stops a search that opens no panel until it has finished, while one runs.</summary>
    private Action? _stopUnanswered;

    /// <summary>
    /// Runs a usage search at a position. References always open the panel and stream into it; the other searches
    /// finish first, then go straight to a single answer or open the panel when there are several.
    /// </summary>
    public async Task FindUsagesAsync(SymbolAtRequest at, UsageSearch search)
    {
        HideHover();
        CloseCodeLists();
        string subject = CurrentSymbols.NavigableAt(new Diff.FilePosition(at.Side == CodeSide.Base ? Diff.LineSide.Left : Diff.LineSide.Right, at.Line, at.Column), inclusiveEnd: true) is { } span
            ? span.Target?.SymbolName is { Length: > 0 } name ? name : span.Reason
            : "the symbol at the caret";

        // A new search replaces the old one (and stops it if it is still running).
        References?.Close();
        _stopUnanswered?.Invoke();
        _stopUnanswered = null;
#pragma warning disable CA2000 // The panel is disposed when it closes (CloseReferences) or, for a search that only navigates, after its answer.
        ReferencesViewModel panel = new(search, subject, OpenReferenceAsync, CloseReferences, _lifetime.Token);
#pragma warning restore CA2000
        if (search == UsageSearch.References)
        {
            References = panel;
            ReferencesFocusRequested?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            _stopUnanswered = panel.Cancel;
        }

        FindUsagesRequest request = new() { PullRequest = Ref, Path = at.Path, Side = at.Side, Line = at.Line, Column = at.Column, Search = search };
        try
        {
            await foreach (UsagesUpdate update in _source.FindUsagesAsync(request, panel.Token).ConfigureAwait(true))
            {
                panel.Apply(update);
            }
        }
        catch (OperationCanceledException) when (panel.Token.IsCancellationRequested)
        {
            panel.Stop("Stopped.");
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled && panel.Token.IsCancellationRequested)
        {
            panel.Stop("Stopped.");
        }
        catch (RpcException ex)
        {
            panel.Stop($"Couldn't ask the engine: {ex.Status.Detail}");
        }
        catch (EngineUnavailableException ex)
        {
            panel.Stop(ex.Message);
        }

        panel.Stop("The search ended early.");
        if (search == UsageSearch.References)
        {
            return;
        }

        if (panel.Token.IsCancellationRequested)
        {
            panel.Dispose();
            return;
        }

        _stopUnanswered = null;

        // Implementations, callers, bases: one answer goes straight there, several open the panel, none says so.
        List<ReferenceRowViewModel> results = panel.Rows;
        if (results.Count == 0)
        {
            Toast = panel.Message ?? $"No {UsageLabels.Noun(search, 0)} found for {Describe(panel.Symbol)}.";
            panel.Dispose();
            return;
        }

        if (results.Count == 1)
        {
            ReferenceRowViewModel only = results[0];
            panel.Dispose();
            if (only.Usage.InMetadata || only.Path.Length == 0)
            {
                Toast = MetadataMessage(only.Location.SymbolName, only.Usage.Assembly);
                return;
            }

            await NavigateToAsync(only.Location).ConfigureAwait(true);
            return;
        }

        References = panel;
        ReferencesFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A result opens where it is (changed file or source view); opening the same one again adds no history.</summary>
    private Task OpenReferenceAsync(ReferenceRowViewModel row)
    {
        if (row.Usage.InMetadata || row.Path.Length == 0)
        {
            Toast = MetadataMessage(row.Location.SymbolName, row.Usage.Assembly);
            return Task.CompletedTask;
        }

        bool again = References?.Opened is { } opened && opened.Path == row.Path && opened.Line == row.Line && opened.Location.Column == row.Location.Column;
        string note = row.Enclosing.Length > 0 && row.Usage.Kind is >= UsageKind.Render
            ? row.Enclosing
            : string.Create(CultureInfo.InvariantCulture, $"{char.ToUpperInvariant(row.KindLabel[0])}{row.KindLabel[1..]} of {Describe(References?.Symbol ?? "")}{(row.HasEnclosing ? $" in {row.Enclosing}" : "")}.");
        return NavigateToAsync(row.Location, note, recordHistory: !again);
    }

    /// <summary>F8 / Shift+F8 from anywhere: the next or previous result, as Visual Studio steps through a results list.</summary>
    public async Task StepReferenceAsync(int direction)
    {
        if (References is not { } panel)
        {
            Toast = "No results to step through: Shift+F12 finds all references.";
            return;
        }

        await panel.StepAsync(direction).ConfigureAwait(true);
    }

    /// <summary>
    /// Go to symbol (Ctrl+T, the palette's @ mode): the engine's camel-hump search over types and members, each with its
    /// kind, container, file and whether it is in this change. Enter goes there with history.
    /// </summary>
    public async Task<(IReadOnlyList<PaletteItemViewModel> Items, string? Note)> SearchSymbolsAsync(string text, CancellationToken cancellationToken)
    {
        SymbolSearchResults reply;
        try
        {
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            reply = await _source.SearchSymbolsAsync(new SearchSymbolsRequest { PullRequest = Ref, Query = text, Side = CodeSide.Head, Limit = 60 }, linked.Token).ConfigureAwait(true);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled)
        {
            throw new OperationCanceledException(ex.Message, ex, cancellationToken);
        }
        catch (RpcException ex)
        {
            return ([], $"Couldn't ask the engine: {ex.Status.Detail}");
        }
        catch (EngineUnavailableException ex)
        {
            return ([], ex.Message);
        }

        if (reply.Status != SymbolStatus.Ready)
        {
            return ([], reply.StatusMessage.Length > 0 ? reply.StatusMessage : "Symbols aren't available for this review.");
        }

        List<PaletteItemViewModel> items = reply.Results.Select(location => new PaletteItemViewModel(
            PaletteItemKind.Symbol,
            location.SymbolName,
            string.Create(CultureInfo.InvariantCulture, $"{(location.Container.Length > 0 ? location.Container + " · " : "")}{location.Path}:{location.Line}"),
            "",
            async () =>
            {
                ShowTab(PullRequestTab.Files);
                await NavigateToAsync(location).ConfigureAwait(true);
            })
        {
            KindText = OutlineKinds.Label(location.SymbolKind),
            Tag = location.OnChangedLine ? "changed in this change" : location.InChange ? "in a changed file" : "",
        }).ToList();
        return (items, null);
    }

    private void CloseReferences(ReferencesViewModel panel)
    {
        if (References == panel)
        {
            References = null;
        }

        panel.Dispose();
    }

    [RelayCommand]
    public void CloseReferencesPanel() => References?.Close();

    /// <summary>
    /// Capture mode's picture of a search under way: a panel holding the first of <paramref name="found"/> as the stream
    /// would (header, a batch, "searched X of Y"), never finished.
    /// </summary>
    internal void ShowSearchInProgress(UsageSearch search, string symbol, CodeSymbolKind kind, IReadOnlyList<SymbolUsage> found, int searched, int total)
    {
        References?.Close();
        ReferencesViewModel panel = new(search, symbol, OpenReferenceAsync, CloseReferences, _lifetime.Token);
        panel.Apply(new UsagesUpdate { Status = SymbolStatus.Ready, Symbol = symbol, SymbolKind = kind });
        UsagesUpdate batch = new() { Status = SymbolStatus.Ready, SearchedDocuments = searched, TotalDocuments = total };
        batch.Usages.AddRange(found);
        panel.Apply(batch);
        References = panel;
    }

    private void ResetReferences()
    {
        _stopUnanswered?.Invoke();
        _stopUnanswered = null;
        References?.Close();
        References = null;
    }
}
