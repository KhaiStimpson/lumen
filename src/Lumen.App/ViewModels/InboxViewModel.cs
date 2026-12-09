using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Grpc.Core;
using Lumen.App.Services;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>
/// The start screen: pull requests waiting on the viewer, their own, and the ones in watched
/// repositories. Pasting a URL or <c>owner/repo#n</c> still opens anything else.
/// </summary>
public sealed partial class InboxViewModel : ObservableObject, IDisposable
{
    private readonly IReviewSource _source;
    private readonly Func<string, Task> _open;
    private readonly Func<LocalBranchRef, Task>? _openLocal;
    private readonly Func<InboxRow, string?, Task>? _openRow;
    private readonly TimeProvider _time;
    private CancellationTokenSource? _watch;

    /// <param name="openRow">Opens a row, at a slice when one is given (the inspector and the 1–9 keys).</param>
    public InboxViewModel(
        IReviewSource source,
        IEnumerable<string> recent,
        Func<string, Task> open,
        TimeProvider? time = null,
        Func<LocalBranchRef, Task>? openLocal = null,
        Func<InboxRow, string?, Task>? openRow = null)
    {
        _source = source;
        _open = open;
        _openLocal = openLocal;
        _openRow = openRow;
        _time = time ?? TimeProvider.System;
        SetRecent(recent);
        Reference = "";
        CreateFacets();
        RefreshRail();
    }

    // Open by reference -----------------------------------------------------------------------------

    public ObservableCollection<string> Recent { get; } = [];

    [ObservableProperty]
    public partial string Reference { get; set; }

    [ObservableProperty]
    public partial string? Error { get; set; }

    public void SetRecent(IEnumerable<string> recent)
    {
        Recent.Clear();
        foreach (string item in recent)
        {
            Recent.Add(item);
        }
    }

    [RelayCommand]
    private Task OpenAsync() => _open(Reference);

    [RelayCommand]
    private Task OpenRecentAsync(string reference)
    {
        Reference = reference;
        return _open(reference);
    }

    // Local branches -------------------------------------------------------------------------------

    /// <summary>Local clones reviewed before, newest first.</summary>
    public ObservableCollection<LocalBranchItemViewModel> LocalBranches { get; } = [];

    public bool HasLocalBranches => LocalBranches.Count > 0;

    public string LocalCountLabel => LocalBranches.Count == 0 ? "" : LocalBranches.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The "Open local branch…" form.</summary>
    [ObservableProperty]
    public partial bool IsLocalFormOpen { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenLocalCommand))]
    public partial string LocalPath { get; set; } = "";

    /// <summary>Empty: the clone's default base (origin/HEAD, main, master or develop).</summary>
    [ObservableProperty]
    public partial string LocalBase { get; set; } = "";

    /// <summary>Empty: the working tree, uncommitted changes included. Otherwise a branch.</summary>
    [ObservableProperty]
    public partial string LocalHead { get; set; } = "";

    [RelayCommand]
    private void ToggleLocalForm() => IsLocalFormOpen = !IsLocalFormOpen;

    [RelayCommand(CanExecute = nameof(CanOpenLocal))]
    private Task OpenLocalAsync() =>
        _openLocal?.Invoke(LocalRef(LocalPath, LocalHead, LocalBase)) ?? Task.CompletedTask;

    private bool CanOpenLocal() => LocalPath.Trim().Length > 0;

    [RelayCommand]
    private static Task OpenLocalItemAsync(LocalBranchItemViewModel? item) => item?.OpenAsync() ?? Task.CompletedTask;

    public static LocalBranchRef LocalRef(string path, string head, string baseRef) => new()
    {
        ClonePath = path.Trim(),
        WorkingTree = head.Trim().Length == 0,
        HeadRef = head.Trim(),
        BaseRef = baseRef.Trim(),
    };

    public async Task LoadLocalBranchesAsync()
    {
        try
        {
            LocalBranches reply = await _source.ListLocalBranchesAsync(CancellationToken.None).ConfigureAwait(true);
            DateTimeOffset now = _time.GetUtcNow();
            LocalBranches.ReplaceWith(reply.Items.Select(i => new LocalBranchItemViewModel(i, r => _openLocal?.Invoke(r) ?? Task.CompletedTask, now)));
        }
        catch (RpcException)
        {
            // The section stays empty; the inbox itself still works.
        }
        catch (EngineUnavailableException)
        {
        }

        OnPropertyChanged(nameof(HasLocalBranches));
        OnPropertyChanged(nameof(LocalCountLabel));
        RebuildRows();
    }

    // Inbox ----------------------------------------------------------------------------------------

    public ObservableCollection<InboxSectionViewModel> Sections { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsLoading { get; private set; } = true;

    /// <summary>GitHub couldn't be reached; the sections keep the last good result.</summary>
    [ObservableProperty]
    public partial string? LoadError { get; private set; }

    [ObservableProperty]
    public partial bool IsAuthenticationError { get; private set; }

    [ObservableProperty]
    public partial string ViewerLogin { get; private set; } = "";

    [ObservableProperty]
    public partial string UpdatedLabel { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsRefreshing { get; private set; }

    public bool IsEmpty => !IsLoading && Sections.All(s => s.Items.Count == 0) && LocalBranches.Count == 0;

    public IEnumerable<InboxItemViewModel> AllItems => Sections.SelectMany(s => s.Items);

    public int UnreadCount => AllItems.Count(i => i.IsUnread);

    /// <summary>Follows the engine's inbox (polled every two minutes) while the start screen is showing.</summary>
    public void Start()
    {
        if (_watch is not null)
        {
            return;
        }

        _watch = new CancellationTokenSource();
        _ = WatchAsync(_watch.Token);
        _ = LoadLocalBranchesAsync();
        _ = LoadSavedViewsAsync();
    }

    public void Stop()
    {
        _watch?.Cancel();
        _watch?.Dispose();
        _watch = null;
    }

    private async Task WatchAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (Inbox inbox in _source.WatchInboxAsync(cancellationToken).ConfigureAwait(true))
            {
                Apply(inbox);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled && cancellationToken.IsCancellationRequested)
        {
        }
        catch (RpcException ex)
        {
            Fail(ex.Status.Detail);
        }
        catch (EngineUnavailableException ex)
        {
            Fail(ex.Message);
        }
    }

    /// <summary>Asks GitHub now (the Refresh button, and when the window regains focus).</summary>
    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsRefreshing)
        {
            return;
        }

        IsRefreshing = true;
        try
        {
            Apply(await _source.ListInboxAsync(refresh: true, CancellationToken.None).ConfigureAwait(true));
            await LoadLocalBranchesAsync().ConfigureAwait(true);
        }
        catch (RpcException ex)
        {
            Fail(ex.Status.Detail);
        }
        catch (EngineUnavailableException ex)
        {
            Fail(ex.Message);
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    [RelayCommand]
    private Task OpenItemAsync(InboxItemViewModel? item) => item is null ? Task.CompletedTask : _open(item.Reference);

    private void Fail(string message)
    {
        LoadError = message;
        IsLoading = false;
    }

    internal void Apply(Inbox inbox)
    {
        LoadError = inbox.Error.Length > 0 ? inbox.Error : null;
        IsAuthenticationError = inbox.IsAuthenticationError;
        if (inbox.ViewerLogin.Length > 0)
        {
            ViewerLogin = inbox.ViewerLogin;
        }

        DateTimeOffset now = _time.GetUtcNow();
        if (inbox.Sections.Count > 0)
        {
            Sections.Clear();
            foreach (InboxSection section in inbox.Sections)
            {
                Sections.Add(new InboxSectionViewModel(section, now));
            }
        }

        UpdatedLabel = inbox.FetchedAt is { } fetched ? $"Updated {InboxItemViewModel.Age(fetched.ToDateTimeOffset(), now)}" : "";
        IsLoading = false;
        RebuildRows();
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(AllItems));
        OnPropertyChanged(nameof(UnreadCount));
    }

    public void Dispose()
    {
        Stop();
        _prepare?.Cancel();
        _prepare?.Dispose();
        _prepare = null;
    }
}
