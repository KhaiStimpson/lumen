using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Grpc.Core;
using Lumen.App.Diff;
using Lumen.App.Diff.Symbols;
using Lumen.App.Services;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>
/// Symbols for the shown file: fetched for head and base when a file is shown, cached
/// per file and side, never blocking the diff, cancelled when the file changes. The status line says how the workspace
/// is loading (the engine's "symbols" progress stage and <see cref="SymbolsReady"/>) and why a file has none.
/// </summary>
public sealed partial class PullRequestViewModel
{
    /// <summary>The engine's progress stage while it builds the code workspace (SymbolLoader.Stage).</summary>
    internal const string SymbolsStage = "symbols";

    private readonly Dictionary<(string Path, CodeSide Side), FileSymbols> _symbolCache = [];
    private CancellationTokenSource? _symbolsLoad;

    /// <summary>The shown file's symbols (head and base), or <see cref="CodeSymbols.None"/> while they load or when there are none.</summary>
    [ObservableProperty]
    public partial CodeSymbols CurrentSymbols { get; private set; } = CodeSymbols.None;

    /// <summary>The workspace: "Loading symbols: reading 67 C# files…", "Symbols ready: …", or why there are none. Empty before any word.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SymbolsStatusLabel), nameof(HasSymbolsStatus), nameof(SymbolsShortLabel), nameof(SymbolsTip))]
    public partial string SymbolsStatus { get; private set; } = "";

    /// <summary>The workspace is still being built.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SymbolsShortLabel))]
    public partial bool IsLoadingSymbols { get; private set; }

    /// <summary>Notes and skipped projects from <see cref="SymbolsReady"/>, one per line, for the status line's tooltip.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SymbolsTip))]
    public partial string? SymbolsDetail { get; private set; }

    /// <summary>Why the shown file has no symbols ("No symbols for this kind of file yet."), or null when it has them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SymbolsStatusLabel), nameof(HasSymbolsStatus), nameof(SymbolsShortLabel), nameof(SymbolsTip))]
    public partial string? FileSymbolsNote { get; private set; }

    /// <summary>What the status line shows: the workspace's state, then the shown file's reason when it has none.</summary>
    public string SymbolsStatusLabel => (SymbolsStatus, FileSymbolsNote) switch
    {
        ("", null) => "",
        ("", var note) => $"Symbols: {note}",
        (var status, null) => status,
        var (status, note) => $"{status} · this file: {note}",
    };

    public bool HasSymbolsStatus => SymbolsStatusLabel.Length > 0;

    /// <summary>The status bar's word for it: the progress while loading, then "Symbols ready" or "No symbols". The why is in <see cref="SymbolsTip"/>.</summary>
    public string SymbolsShortLabel => IsLoadingSymbols ? SymbolsStatus
        : !HasSymbolsStatus ? ""
        : FileSymbolsNote is not null || SymbolsStatus.StartsWith("No symbols", StringComparison.Ordinal) ? "No symbols"
        : "Symbols ready";

    /// <summary>The full symbols status and its notes, for the status bar's tooltip.</summary>
    public string SymbolsTip => string.IsNullOrEmpty(SymbolsDetail) ? SymbolsStatusLabel : SymbolsStatusLabel + Environment.NewLine + SymbolsDetail;

    private void OnSymbolsProgress(string message)
    {
        // The head's "Symbols ready…" / "No symbols…" and the base's "Base symbols ready…" / "Base symbols aren't
        // available…" end a load; anything else ("Loading symbols: …", "Loading base symbols: …") is one under way.
        IsLoadingSymbols = !(message.StartsWith("Symbols ready", StringComparison.Ordinal) || message.StartsWith("No symbols", StringComparison.Ordinal)
            || message.StartsWith("Base symbols", StringComparison.Ordinal));
        SymbolsStatus = message;
    }

    private void ApplySymbolsReady(SymbolsReady ready)
    {
        IsLoadingSymbols = false;
        SymbolsStatus = ready.Status == SymbolStatus.Ready
            ? ready.Message.Length > 0 ? ready.Message : string.Create(CultureInfo.InvariantCulture, $"Symbols ready: {ready.Files} files in {ready.Projects} projects")
            : $"No symbols: {(ready.Message.Length > 0 ? ready.Message : "the code couldn't be read")}";
        List<string> detail = ready.SkippedProjects.Select(s => $"Skipped {s}").Concat(ready.Notes).ToList();
        SymbolsDetail = detail.Count == 0 ? null : string.Join('\n', detail);

        // Files asked about while the workspace was failing have their answer; anything not READY may be better now.
        foreach ((string Path, CodeSide Side) key in _symbolCache.Where(p => p.Value.Status != SymbolStatus.Ready).Select(p => p.Key).ToList())
        {
            _symbolCache.Remove(key);
        }

        if (ShownPath is { } path && !CurrentSymbols.IsReady(LineSide.Right))
        {
            _ = LoadSymbolsAsync(path);
        }
    }

    /// <summary>The path in the centre: the selected changed file, or the source view's file.</summary>
    public string? ShownPath => Source?.Path ?? SelectedFile?.Path;

    /// <summary>
    /// A file's symbols for one side, from the cache or the engine. A failure is an answer too ("couldn't ask the engine"),
    /// never an exception; only READY and final statuses are cached.
    /// </summary>
    public async Task<FileSymbols> GetFileSymbolsAsync(string path, CodeSide side, CancellationToken cancellationToken)
    {
        if (_symbolCache.TryGetValue((path, side), out FileSymbols? cached))
        {
            return cached;
        }

        FileSymbols symbols;
        try
        {
            symbols = await _source.GetFileSymbolsAsync(new FileSymbolsRequest { PullRequest = Ref, Path = path, Side = side }, cancellationToken).ConfigureAwait(true);
        }
        catch (RpcException ex) when (ex.StatusCode != StatusCode.Cancelled)
        {
            return new FileSymbols { Path = path, Side = side, Status = SymbolStatus.NotAvailable, StatusMessage = $"Couldn't ask the engine: {ex.Status.Detail}" };
        }
        catch (EngineUnavailableException ex)
        {
            return new FileSymbols { Path = path, Side = side, Status = SymbolStatus.NotAvailable, StatusMessage = ex.Message };
        }

        if (symbols.Status is SymbolStatus.Ready or SymbolStatus.UnsupportedFile)
        {
            _symbolCache[(path, side)] = symbols;
        }

        return symbols;
    }

    /// <summary>Starts loading the shown file's symbols (head, then base when the diff has removed lines); the diff is already up.</summary>
    private async Task LoadSymbolsAsync(string path)
    {
        // No await before this load is the current one: two selections in a row (the first file chosen on open, then the
        // reader's) would otherwise each wait on the same cancellation and resume in either order, and the older one
        // could clear the newer one's symbols after they arrived.
        CancellationTokenSource? previous = _symbolsLoad;
        CancellationTokenSource load = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, _watchCts.Token);
        _symbolsLoad = load;
        CancellationToken token = load.Token;
        if (previous is not null)
        {
            await previous.CancelAsync().ConfigureAwait(true);
            previous.Dispose();
            if (_symbolsLoad != load || ShownPath != path)
            {
                return;
            }
        }

        if (CurrentSymbols.Path != path)
        {
            CurrentSymbols = CodeSymbols.None;
            FileSymbolsNote = null;
        }

        try
        {
            Task<FileSymbols> headTask = GetFileSymbolsAsync(path, CodeSide.Head, token);
            Task<FileSymbols> baseTask = GetFileSymbolsAsync(path, CodeSide.Base, token);
            FileSymbols head = await headTask.ConfigureAwait(true);
            if (load.IsCancellationRequested || ShownPath != path)
            {
                return;
            }

            // Head first: most rows are head rows, and they shouldn't wait for the base.
            CurrentSymbols = new CodeSymbols(path, head, null);
            FileSymbolsNote = head.Status == SymbolStatus.Ready ? null : Reason(head);
            FileSymbols @base = await baseTask.ConfigureAwait(true);
            if (!load.IsCancellationRequested && ShownPath == path && @base.Status == SymbolStatus.Ready)
            {
                CurrentSymbols = new CodeSymbols(path, head, @base);
            }
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested)
        {
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled && load.IsCancellationRequested)
        {
        }
    }

    /// <summary>A status in words, from the reply or the contract's meaning.</summary>
    internal static string Reason(FileSymbols symbols) => symbols.StatusMessage.Length > 0 ? symbols.StatusMessage : symbols.Status switch
    {
        SymbolStatus.UnsupportedFile => "No symbols for this kind of file yet.",
        SymbolStatus.SideNotAvailable => "The base side has no symbols yet.",
        _ => "Symbols aren't available.",
    };

    private void ResetSymbols()
    {
        _symbolsLoad?.Cancel();
        _symbolCache.Clear();
        CurrentSymbols = CodeSymbols.None;
        FileSymbolsNote = null;
        SymbolsStatus = "";
        SymbolsDetail = null;
        IsLoadingSymbols = false;
    }
}
