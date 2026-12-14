using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumen.App.Services;
using Lumen.Contracts;
using Lumen.Domain;

namespace Lumen.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly IReviewSource _source;
    private readonly AppSettings _settings;
    private readonly string _settingsPath;
    private readonly TimeProvider _time;

    public MainWindowViewModel(IReviewSource source, AppSettings settings, string settingsPath, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _source = source;
        _settings = settings;
        _settingsPath = settingsPath;
        Home = new InboxViewModel(source, settings.RecentPullRequests, OpenAsync, _time, openLocal: OpenLocalAsync, openRow: OpenRowAsync);
        RestoreInboxState();
        InboxSettings = new InboxSettingsViewModel(source);
        InboxSettings.Saved += async (_, _) =>
        {
            await Home.RefreshAsync().ConfigureAwait(true);
            await Home.LoadSavedViewsAsync().ConfigureAwait(true);
        };
        Palette = new CommandPaletteViewModel(PaletteSources)
        {
            // Ctrl+T: the open review's symbols.
            SymbolSearch = (text, ct) => PullRequest is { } review
                ? review.SearchSymbolsAsync(text, ct)
                : Task.FromResult<(IReadOnlyList<PaletteItemViewModel>, string?)>(([], "Open a review to search its symbols.")),
        };
        Review = new ReviewSettingsViewModel(source);
        Appearance = new AppearanceViewModel(settings, settingsPath);
        Appearance.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppearanceViewModel.TestsInOneSlice) && PullRequest is { } pr)
            {
                pr.Slices.TestsInOneSlice = Appearance.TestsInOneSlice;
            }
        };
        Review.Saved += (_, _) =>
        {
            if (PullRequest is { } pr)
            {
                pr.NeedsReanalysis = true;
            }
        };
        Current = Home;
        Home.Start();
    }

    public InboxViewModel Home { get; }

    public InboxSettingsViewModel InboxSettings { get; }

    public bool IsHome => Current == Home;

    /// <summary>The window came back to the foreground: refresh what's on screen (polled, and on focus).</summary>
    public Task OnActivatedAsync() => IsHome ? Home.RefreshAsync() : Task.CompletedTask;

    public ReviewSettingsViewModel Review { get; }

    public AppearanceViewModel Appearance { get; }

    public AboutViewModel About { get; } = new();

    /// <summary>The review view's list pane (slices and files); null uses the built-in default.</summary>
    public double? LeftPaneWidth => _settings.LeftPaneWidth;

    public void SaveLeftPaneWidth(double left)
    {
        _settings.LeftPaneWidth = left;
        _settings.Save(_settingsPath);
    }

    /// <summary>The docked inspector's width: one value for the inbox, review and Feedback (Sagaro standard section 3).</summary>
    public double InspectorWidth => _settings.InspectorWidth;

    public void SaveInspectorWidth(double width)
    {
        double clamped = Math.Max(AppSettings.MinimumInspectorWidth, width);
        if (Math.Abs(clamped - _settings.InspectorWidth) < 0.5)
        {
            return;
        }

        _settings.InspectorWidth = clamped;
        _settings.Save(_settingsPath);
        OnPropertyChanged(nameof(InspectorWidth));
    }

    /// <summary>The Settings overlay: modal, closed by Escape or a click outside.</summary>
    [ObservableProperty]
    public partial bool IsSettingsOpen { get; set; }

    [ObservableProperty]
    public partial SettingsSection Section { get; set; }

    public string SourceDescription => _source.Description;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PullRequest), nameof(IsPullRequestOpen), nameof(IsHome), nameof(WindowTitle))]
    public partial object Current { get; set; }

    /// <summary>The taskbar and Alt+Tab name: the open pull request, then the product.</summary>
    public string WindowTitle => PullRequest is { } pr ? $"{pr.NumberLabel} {pr.Title} — Sagaro Review" : "Sagaro Review";

    partial void OnCurrentChanged(object oldValue, object newValue)
    {
        if (oldValue is PullRequestViewModel previous)
        {
            previous.PropertyChanged -= OnPullRequestPropertyChanged;
        }

        if (newValue is PullRequestViewModel next)
        {
            next.PropertyChanged += OnPullRequestPropertyChanged;
        }
    }

    private void OnPullRequestPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PullRequestViewModel.Title) or nameof(PullRequestViewModel.NumberLabel))
        {
            OnPropertyChanged(nameof(WindowTitle));
        }
    }

    partial void OnCurrentChanged(object value)
    {
        // The inbox polls only while it is on screen.
        if (value == Home)
        {
            Home.Start();
        }
        else
        {
            Home.Stop();
        }
    }

    public PullRequestViewModel? PullRequest => Current as PullRequestViewModel;

    public bool IsPullRequestOpen => PullRequest is not null;

    /// <summary>Ctrl+K. Its input is the title bar's search box.</summary>
    public CommandPaletteViewModel Palette { get; }

    /// <summary>Asks the view to open a link (e.g. "Open on GitHub").</summary>
    public event EventHandler<string>? OpenUrlRequested;

    /// <summary>Opens a web page in the browser (the window checks it is a web link first).</summary>
    public void OpenUrl(string url) => OpenUrlRequested?.Invoke(this, url);

    private List<PaletteItemViewModel> PaletteSources()
    {
        PullRequestViewModel? pr = PullRequest;
        List<PaletteItemViewModel> items = new();
        PaletteItemViewModel Action(string title, string shortcut, Func<Task> run, string detail = "") =>
            new(PaletteItemKind.Action, title, detail, shortcut, run);
        Task Do(Action action)
        {
            action();
            return Task.CompletedTask;
        }

        if (pr is not null)
        {
            foreach (FileEntryViewModel file in (pr.HasScope ? pr.ScopeFiles : pr.Files))
            {
                items.Add(new PaletteItemViewModel(PaletteItemKind.File, file.Name, file.Path, "", async () =>
                {
                    pr.ShowTab(PullRequestTab.Files);
                    await pr.SelectFileAsync(file).ConfigureAwait(true);
                }));
            }

            if (pr.Feedback.HasFeedbackMode)
            {
                FeedbackActions(pr, items);
            }

            items.Add(Action("Next open thread", "N", pr.NextThreadAsync));
            items.Add(Action("Previous open thread", "Shift+N", pr.PreviousThreadAsync));
            items.Add(Action("Next change", "]", () => Do(pr.NextChange)));
            items.Add(Action("Previous change", "[", () => Do(pr.PreviousChange)));
            items.Add(Action("Dossier: what the member at the caret touches", "D", () => Do(pr.ShowDossier)));
            items.Add(Action(pr.Dossier.IsDossierPinned ? "Unpin the Dossier" : "Pin the Dossier to this member", "P", () => Do(pr.Dossier.ToggleDossierPin)));
            items.Add(Action("Show keyboard shortcuts", "?", () => Do(() => pr.IsKeysOpen = true)));
            if (pr.CanPost)
            {
                items.Add(Action("Review tab: your comments and what's open", "R", () => Do(() => pr.IsTrayOpen = true)));
                items.Add(Action("Submit review…", "Ctrl+Enter", () => Do(() => pr.OpenSubmit()), "Check the review, then post it"));
                items.Add(Action("Submit review: Comment…", "", () => Do(() => pr.OpenSubmit(Lumen.Contracts.ReviewEvent.Comment))));
                if (pr.CanApprove)
                {
                    items.Add(Action("Submit review: Approve…", "", () => Do(() => pr.OpenSubmit(Lumen.Contracts.ReviewEvent.Approve))));
                    items.Add(Action("Submit review: Request changes…", "", () => Do(() => pr.OpenSubmit(Lumen.Contracts.ReviewEvent.RequestChanges))));
                }
            }

            items.Add(Action(pr.IsSplitView ? "Unified view" : "Split view (side by side)", "S", () => Do(pr.ToggleSplitView)));
            items.Add(Action(pr.IgnoreWhitespace ? "Show whitespace changes" : "Ignore whitespace", "W", () => Do(pr.ToggleIgnoreWhitespace)));
            if (pr.CanShowSinceLastReview)
            {
                items.Add(Action(pr.ShowSinceLastReview ? "Show all changes" : "Since last review", "", () => Do(() => pr.ShowSinceLastReview = !pr.ShowSinceLastReview), pr.LastReviewedLabel));
            }

            items.Add(Action(pr.ShowFullFile ? "Show only the changes" : "Show the full file", "X", () => Do(() => pr.ShowFullFile = !pr.ShowFullFile)));
            items.Add(Action("Find in file", "Ctrl+F", () => Do(pr.Find.OpenFind)));
            items.Add(Action("Go to line", "Ctrl+G", () => Do(pr.OpenGoToLine)));
            items.Add(Action(pr.WordWrap ? "Stop wrapping long lines" : "Wrap long lines", "Ctrl+E, W", () => Do(pr.ToggleWordWrap)));
            items.Add(Action("Go to definition", "F12", pr.GoToDefinitionAtCaretAsync, "The symbol at the caret; Ctrl+click works too"));
            items.Add(Action("Peek definition", "Alt+F12", pr.PeekDefinitionAtCaretAsync, "Inline, under the line"));
            items.Add(Action("Quick info", "Ctrl+K, Ctrl+I", pr.ShowHoverAtCaretAsync, "Signature and documentation of the symbol at the caret"));
            items.Add(Action("Find all references", "Shift+F12", pr.FindAllReferencesAtCaretAsync, "Of the symbol at the caret, grouped by file, changed files first"));
            items.Add(Action("Go to implementation", "Ctrl+F12", pr.GoToImplementationAtCaretAsync));
            items.Add(Action("Find callers", "Ctrl+K, Ctrl+T", pr.FindCallersAtCaretAsync));
            items.Add(Action("Go to base", "Alt+Home", pr.GoToBaseAtCaretAsync, "Base types, interfaces, overridden and implemented members"));
            items.Add(Action("Go to symbol", "Ctrl+T", () => Do(Palette.OpenSymbols), "Types and members in this review"));
            items.Add(Action("File outline", "Ctrl+F2", () => Do(pr.OpenOutline), "Types and members of the shown file"));
            if (pr.IsReferencesOpen)
            {
                items.Add(Action("Next result", "F8", () => pr.StepReferenceAsync(+1)));
                items.Add(Action("Previous result", "Shift+F8", () => pr.StepReferenceAsync(-1)));
                items.Add(Action("Close the results", "Esc", () => Do(pr.CloseReferencesPanel)));
            }

            items.Add(Action(Diff.CodeAreaSettings.Current.MemberLenses ? "Hide member lenses" : "Show member lenses", "",
                () => Do(() => Diff.CodeAreaSettings.Current.MemberLenses = !Diff.CodeAreaSettings.Current.MemberLenses), "Reference counts above changed members"));
            items.Add(Action("Navigate back", "Alt+Left", pr.GoBackAsync, pr.History.BackTarget?.Label ?? "Nothing yet"));
            items.Add(Action("Navigate forward", "Alt+Right", pr.GoForwardAsync, pr.History.ForwardTarget?.Label ?? "Nothing yet"));
            if (pr.IsSourceView)
            {
                items.Add(Action("Back to the change", "", pr.CloseSourceAsync, "Leave the read-only source view"));
            }

            items.Add(Action("Zoom in", "Ctrl++", () => Do(Diff.CodeAreaSettings.Current.ZoomIn)));
            items.Add(Action("Zoom out", "Ctrl+−", () => Do(Diff.CodeAreaSettings.Current.ZoomOut)));
            items.Add(Action("Reset zoom to 100%", "Ctrl+0", () => Do(Diff.CodeAreaSettings.Current.ResetZoom)));
            items.Add(View("Slices", "G S", 'S'));
            items.Add(View("Files", "G F", 'F'));
            items.Add(new PaletteItemViewModel(PaletteItemKind.View, "Conversation", "", "", async () =>
            {
                await pr.Feedback.ShowReviewModeAsync().ConfigureAwait(true);
                pr.ShowTab(PullRequestTab.Conversation);
            }));
            items.Add(View("Commits", "G C", 'C'));
            items.Add(View("Checks", "G K", 'K'));
            items.Add(View("Feedback", "G B", 'B'));
            if (pr.Url.Length > 0)
            {
                items.Add(Action("Open on GitHub", "", () => Do(() => OpenUrlRequested?.Invoke(this, pr.Url))));
            }

            items.Add(Action("Re-analyse", "", () => pr.RefreshCommand.ExecuteAsync(null)));
            items.Add(Action("Export anonymized slicing report…", "", ExportSlicingReportAsync, "Counts and stand-ins only; read it before you save it"));
            items.Add(View("Inbox", "G I", 'I'));
        }
        else
        {
            items.Add(Action("Refresh the inbox", "", Home.RefreshAsync));
        }

        foreach (InboxItemViewModel item in Home.AllItems)
        {
            items.Add(new PaletteItemViewModel(PaletteItemKind.PullRequest, $"{item.NumberLabel} {item.Title}", item.Reference, "", () => OpenAsync(item.Reference)));
        }

        foreach (string recent in _settings.RecentPullRequests.Where(r => Home.AllItems.All(i => !i.Reference.Equals(r, StringComparison.OrdinalIgnoreCase))))
        {
            items.Add(new PaletteItemViewModel(PaletteItemKind.PullRequest, recent, "Recent", "", () => OpenAsync(recent)));
        }

        items.Add(Action("Open settings", "Ctrl+,", OpenAppSettingsAsync));
        items.Add(Action("Settings: Appearance", "", () => OpenSettingsAsync(SettingsSection.Appearance)));
        items.Add(Action("Settings: Reading", "", () => OpenSettingsAsync(SettingsSection.Reading)));
        items.Add(Action("About Sagaro Review", "", () => OpenSettingsAsync(SettingsSection.About), "Version, commit and links"));
        items.Add(Action("Settings: Inbox", "", () => OpenSettingsAsync(SettingsSection.Inbox)));
        items.Add(Action("Settings: Files", "", OpenReviewSettingsAsync));
        return items;

        PaletteItemViewModel View(string title, string chord, char key) =>
            new(PaletteItemKind.View, title, "", chord, () => GoToViewAsync(key));
    }

    /// <summary>"Feedback: …": open it (Shift+F), group by reviewer, or the changes since someone's review.</summary>
    private static void FeedbackActions(PullRequestViewModel pr, List<PaletteItemViewModel> items)
    {
        static PaletteItemViewModel Action(string title, string shortcut, Func<Task> run, string detail = "") =>
            new(PaletteItemKind.Action, title, detail, shortcut, run);

        items.Add(pr.Feedback.IsFeedbackMode
            ? Action("Feedback: back to Review", "Shift+F", pr.Feedback.ToggleFeedbackAsync, "Where you left it")
            : Action("Feedback: open", "Shift+F", pr.Feedback.ToggleFeedbackAsync, "On the thread at the caret, if there is one"));
        List<string> reviewers = pr.Feedback.FeedbackReviewers.Where(r => !r.IsBot).Select(r => r.Login).ToList();
        int bots = pr.Feedback.FeedbackItems.Where(i => i.IsBot).Select(i => i.Reviewer).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        string who = string.Join(", ", reviewers) + (bots == 0 ? "" : bots == 1 ? ", 1 bot" : $", {bots} bots");
        items.Add(Action("Feedback: group by reviewer", "", () =>
        {
            pr.Feedback.OpenFeedback(null);
            pr.Feedback.FeedbackGrouping = FeedbackGrouping.Reviewer;
            return Task.CompletedTask;
        }, who.TrimStart(',', ' ')));
        foreach ((string login, string sha) in pr.Feedback.SinceBases())
        {
            bool mine = FeedbackRules.SameLogin(login, pr.ViewerLogin);
            int commits = pr.Commits.ToList().FindIndex(c => c.Model.Sha == sha) is >= 0 and var index ? pr.Commits.Count - index - 1 : -1;
            items.Add(Action(mine ? "Feedback: changes since my review" : $"Feedback: changes since {login}'s review", "", () =>
            {
                pr.Feedback.ShowSinceReview(login);
                return Task.CompletedTask;
            }, commits switch { < 0 => FeedbackRules.ShortSha(sha), 1 => "1 commit", _ => $"{commits} commits" }));
        }
    }

    /// <summary>The filter, grouping and sort the inbox was left with; saved again whenever they change.</summary>
    private void RestoreInboxState()
    {
        if (Enum.TryParse<InboxGroupBy>(_settings.InboxGroupBy, out InboxGroupBy group))
        {
            Home.GroupBy = group;
        }

        if (Enum.TryParse<InboxSortBy>(_settings.InboxSortBy, out InboxSortBy sort))
        {
            Home.SortBy = sort;
        }

        Home.SetQuery(_settings.InboxQuery ?? InboxViewModel.AllQuery);
        Home.StateChanged += (_, _) =>
        {
            (string query, string groupBy, string sortBy) = (Home.Query, Home.GroupBy.ToString(), Home.SortBy.ToString());
            if (query == _settings.InboxQuery && groupBy == _settings.InboxGroupBy && sortBy == _settings.InboxSortBy)
            {
                return;
            }

            (_settings.InboxQuery, _settings.InboxGroupBy, _settings.InboxSortBy) = (query, groupBy, sortBy);
            _settings.Save(_settingsPath);
        };
    }

    /// <summary>An inbox row, at a slice when the inspector or the 1–9 keys asked for one.</summary>
    public Task OpenRowAsync(InboxRow row, string? sliceId) =>
        row.Local is { } local ? OpenLocalAsync(local.Ref, sliceId) : OpenAsync(row.Reference, sliceId);

    public Task OpenAsync(string reference) => OpenAsync(reference, null);

    public async Task OpenAsync(string reference, string? sliceId)
    {
        if (TryParseLocal(reference) is { } local)
        {
            await OpenLocalAsync(local, sliceId).ConfigureAwait(true);
            return;
        }

        if (!PullRequestKey.TryParse(reference, out PullRequestKey? key))
        {
            Home.Error = "Use a GitHub pull request URL, owner/repo#123, or a local clone's folder.";
            return;
        }

        if (PullRequest is { } existing)
        {
            await existing.DisposeAsync().ConfigureAwait(true);
        }

        string canonical = key.ToString();
        _settings.RememberPullRequest(canonical);
        _settings.Save(_settingsPath);
        Home.SetRecent(_settings.RecentPullRequests);
        Home.Error = null;

        PullRequestViewModel pullRequest = new(_source, new PullRequestRef
        {
            Owner = key.Repository.Owner,
            Name = key.Repository.Name,
            Number = key.Number,
        }, _time)
        {
            Slices = { StartSliceId = sliceId },
        };
        pullRequest.IsSplitView = _settings.SplitView;
        FollowFeedbackSettings(pullRequest, canonical);
        pullRequest.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PullRequestViewModel.IsSplitView) && _settings.SplitView != pullRequest.IsSplitView)
            {
                _settings.SplitView = pullRequest.IsSplitView;
                _settings.Save(_settingsPath);
            }
        };
        FollowTestsSetting(pullRequest);
        Current = pullRequest;
        pullRequest.Start();
    }

    /// <summary>
    /// Where the pull request opens (Review or Feedback) follows the rules unless the user chose by hand before; a
    /// choice by hand is remembered, and so is having seen Feedback (the "Already reviewed" card goes away).
    /// </summary>
    private void FollowFeedbackSettings(PullRequestViewModel review, string reference)
    {
        review.Feedback.ChooseModeOnOpen = true;
        review.Feedback.RememberedMode = _settings.PullRequestModes.TryGetValue(reference, out string? mode) && Enum.TryParse<ReviewMode>(mode, out ReviewMode parsed) ? parsed : null;
        review.Feedback.FeedbackSeen = _settings.FeedbackSeen.Contains(reference, StringComparer.OrdinalIgnoreCase);
        review.Feedback.ModeChosen += (_, chosen) =>
        {
            _settings.RememberMode(reference, chosen.ToString());
            _settings.Save(_settingsPath);
        };
        review.Feedback.FeedbackOpened += (_, _) =>
        {
            _settings.RememberFeedbackSeen(reference);
            _settings.Save(_settingsPath);
        };
    }

    /// <summary>Where tests go is one setting: the review starts with it, and the slice list's menu changes it for every review.</summary>
    private void FollowTestsSetting(PullRequestViewModel review)
    {
        // Word wrap is remembered per user like the split view.
        review.WordWrap = _settings.WordWrap;
        review.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PullRequestViewModel.WordWrap) && _settings.WordWrap != review.WordWrap)
            {
                _settings.WordWrap = review.WordWrap;
                _settings.Save(_settingsPath);
            }
        };

        review.Slices.TestsInOneSlice = Appearance.TestsInOneSlice;
        review.Slices.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SlicesViewModel.TestsInOneSlice))
            {
                Appearance.TestsInOneSlice = review.Slices.TestsInOneSlice;
            }
        };
    }

    /// <summary>
    /// A local clone from the go-to box: "C:\src\app" (the working tree against the default base), "C:\src\app@feature/x"
    /// (a branch) or "C:\src\app@feature/x..main" (a branch against a named base).
    /// </summary>
    public static LocalBranchRef? TryParseLocal(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            return null;
        }

        string text = reference.Trim().Trim('"');

        // A network or device path (\\server\share, //server/share, \\?\UNC\...) is never probed: this runs on the UI
        // thread, and an unreachable server holds Directory.Exists for about 20 seconds.
        if (text.Length >= 2 && text[0] is '\\' or '/' && text[1] is '\\' or '/')
        {
            return null;
        }

        int at = text.LastIndexOf('@');
        (string path, string rest) = at > 2 ? (text[..at], text[(at + 1)..]) : (text, "");
        if (!System.IO.Path.IsPathRooted(path) || !System.IO.Directory.Exists(path))
        {
            return null;
        }

        string[] range = rest.Split("..", 2);
        return InboxViewModel.LocalRef(path, range[0], range.Length > 1 ? range[1] : "");
    }

    /// <summary>Opens a local clone read-only: same slicing, marks and flags; posting controls are hidden.</summary>
    public Task OpenLocalAsync(LocalBranchRef local) => OpenLocalAsync(local, null);

    public async Task OpenLocalAsync(LocalBranchRef local, string? sliceId)
    {
        if (PullRequest is { } existing)
        {
            await existing.DisposeAsync().ConfigureAwait(true);
        }

        Home.Error = null;
        PullRequestViewModel review = new(_source, new WatchPullRequestRequest { Local = local.Clone() }, _time)
        {
            IsSplitView = _settings.SplitView,
            Slices = { StartSliceId = sliceId },
        };
        FollowTestsSetting(review);
        Current = review;
        review.Start();
    }

    [RelayCommand]
    private async Task GoHomeAsync()
    {
        if (PullRequest is { } existing)
        {
            await existing.DisposeAsync().ConfigureAwait(true);
        }

        Current = Home;
    }

    [RelayCommand]
    private Task OpenReviewSettingsAsync() => OpenSettingsAsync(SettingsSection.Files);

    /// <summary>The rail gear, Ctrl+, and "Open settings": Settings at its first section.</summary>
    [RelayCommand]
    private Task OpenAppSettingsAsync() => OpenSettingsAsync(SettingsSection.Appearance);

    [RelayCommand]
    private void OpenPalette() => Palette.Open();

    /// <summary>Opens on <paramref name="section"/>; review settings load for the open pull request's repository.</summary>
    public Task OpenSettingsAsync(SettingsSection section)
    {
        Section = section;
        IsSettingsOpen = true;
        return Task.WhenAll(Review.LoadAsync(PullRequest?.Ref), InboxSettings.LoadAsync());
    }

    [RelayCommand]
    private void ShowSection(SettingsSection section) => Section = section;

    [RelayCommand]
    private void CloseSettings()
    {
        IsSettingsOpen = false;
    }

    /// <summary>Closes Settings so the fresh analysis is what the reviewer sees next.</summary>
    [RelayCommand]
    private Task ReanalyseAsync()
    {
        IsSettingsOpen = false;
        return PullRequest?.ReanalyseCommand.ExecuteAsync(null) ?? Task.CompletedTask;
    }

    /// <summary>
    /// The views a G-chord reaches (Sagaro standard section 10): I Inbox, S Slices, F Files, C Commits, K Checks,
    /// B Feedback. Review views leave Feedback first. Returns false when the view isn't there to go to.
    /// </summary>
    public async Task<bool> GoToViewAsync(char key)
    {
        if (key == 'I')
        {
            if (IsHome)
            {
                return false;
            }

            await GoHomeCommand.ExecuteAsync(null).ConfigureAwait(true);
            return true;
        }

        if (PullRequest is not { } pr)
        {
            return false;
        }

        if (key == 'B')
        {
            pr.Feedback.ShowFeedbackMode();
            return true;
        }

        if (key is not ('S' or 'F' or 'C' or 'K'))
        {
            return false;
        }

        await pr.Feedback.ShowReviewModeAsync().ConfigureAwait(true);
        switch (key)
        {
            case 'S':
                pr.ShowSlices();
                break;
            case 'F':
                pr.ShowFiles();
                break;
            case 'C':
                pr.ShowTab(PullRequestTab.Commits);
                break;
            default:
                pr.ShowTab(PullRequestTab.Checks);
                break;
        }

        return true;
    }
}
