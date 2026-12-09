using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Grpc.Core;
using Lumen.App.Services;
using Lumen.Contracts;
using Lumen.Domain;

namespace Lumen.App.ViewModels;

public enum InboxGroupBy
{
    WhoseTurn,
    Repository,
    None,
}

public enum InboxSortBy
{
    Updated,
    ToRead,
    Changed,
    Oldest,
}

/// <summary>
/// The inbox as a triage workbench: one query drives the list; the rail, the facet buttons
/// and saved views only write queries. Filtering runs over the inbox already held, so it never waits on GitHub.
/// </summary>
public sealed partial class InboxViewModel
{
    public const string AllQuery = "";

    private static readonly (string Name, string Query)[] BuiltIn =
    [
        ("Waiting on me", "is:requested"),
        ("Mine", "is:mine"),
        ("Watched", "is:watched"),
        ("All followed", AllQuery),
        ("Local branches", "is:local"),
    ];

    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);
    private readonly List<SavedInboxView> _savedViews = [];
    private List<InboxRow> _rows = [];
    private bool _committing;
    private bool _filterFocused;
    private bool _suggestionsDismissed;
    private RailItemViewModel? _renaming;

    /// <summary>Every row the query runs over: the three inbox sections, then local branches.</summary>
    public IReadOnlyList<InboxRow> Rows => _rows;

    public QueryContext QueryContext => new(ViewerLogin, _time.GetUtcNow());

    /// <summary>Raised when the query, grouping or sort changes, so the window can remember them.</summary>
    public event EventHandler? StateChanged;

    // ------------------------------------------------------------------ the query field

    /// <summary>Finished <c>key:value</c> terms, shown as chips before the text.</summary>
    public ObservableCollection<QueryChipViewModel> Chips { get; } = [];

    /// <summary>What is being typed after the chips: free text and an unfinished term.</summary>
    [ObservableProperty]
    public partial string QueryText { get; set; } = "";

    /// <summary>The whole query: chips, then the text.</summary>
    public string Query => string.Join(' ', Chips.Select(c => c.Text).Append(QueryText.Trim()).Where(t => t.Length > 0));

    public InboxQuery ParsedQuery => InboxQuery.Parse(Query);

    public bool HasQuery => Query.Length > 0;

    partial void OnQueryTextChanged(string value)
    {
        if (_committing)
        {
            return;
        }

        if (value.Length > 0 && char.IsWhiteSpace(value[^1]))
        {
            CommitText();
            return;
        }

        _suggestionsDismissed = false;
        QueryChanged();
    }

    /// <summary>Moves every finished <c>key:value</c> word of the text into a chip; free words stay as text.</summary>
    public void CommitText()
    {
        List<string> kept = new();
        foreach (string word in InboxQuery.Tokens(QueryText))
        {
            if (InboxQuery.ParseTerm(word) is { IsText: false, IsEmpty: false } term)
            {
                Chips.Add(new QueryChipViewModel(term, RemoveChip));
            }
            else
            {
                kept.Add(word);
            }
        }

        SetText(kept.Count == 0 ? "" : string.Join(' ', kept) + " ");
        QueryChanged();
    }

    /// <summary>Replaces the whole query (the rail, saved views, relaxations, facets).</summary>
    public void SetQuery(string query)
    {
        Chips.Clear();
        List<string> text = new();
        foreach (QueryTerm term in InboxQuery.Parse(query).Terms)
        {
            if (!term.IsText && !term.IsEmpty)
            {
                Chips.Add(new QueryChipViewModel(term, RemoveChip));
            }
            else
            {
                text.Add(term.ToString());
            }
        }

        SetText(string.Join(' ', text));
        _suggestionsDismissed = true;
        QueryChanged();
    }

    private void SetText(string text)
    {
        _committing = true;
        try
        {
            QueryText = text;
        }
        finally
        {
            _committing = false;
        }
    }

    private void RemoveChip(QueryChipViewModel chip)
    {
        Chips.Remove(chip);
        QueryChanged();
    }

    /// <summary>Backspace in an empty field: the last chip goes.</summary>
    public bool RemoveLastChip()
    {
        if (QueryText.Length > 0 || Chips.Count == 0)
        {
            return false;
        }

        RemoveChip(Chips[^1]);
        return true;
    }

    /// <summary>Esc: closes suggestions, then clears the text, then the query.</summary>
    public bool ClearStep()
    {
        if (IsSuggesting)
        {
            _suggestionsDismissed = true;
            RefreshSuggestions();
            return true;
        }

        if (QueryText.Length > 0)
        {
            SetText("");
            QueryChanged();
            return true;
        }

        if (Chips.Count > 0)
        {
            SetQuery(AllQuery);
            return true;
        }

        return false;
    }

    [RelayCommand]
    private void ClearQuery() => SetQuery(AllQuery);

    /// <summary>
    /// Enter in the field: a pasted pull request or clone folder opens; an unfinished term becomes a chip; otherwise
    /// the selected row opens.
    /// </summary>
    public async Task SubmitAsync()
    {
        string text = QueryText.Trim();
        if (IsSuggesting && SelectedSuggestion is { } suggestion && InboxQuery.Tokens(QueryText).LastOrDefault() is { } last && last.Contains(':', StringComparison.Ordinal))
        {
            AcceptSuggestion(suggestion);
            return;
        }

        if (Chips.Count == 0 && text.Length > 0 && (PullRequestKey.TryParse(text, out _) || MainWindowViewModel.TryParseLocal(text) is not null))
        {
            Reference = text;
            await _open(text).ConfigureAwait(true);
            return;
        }

        if (InboxQuery.Tokens(text).Any(w => InboxQuery.ParseTerm(w) is { IsText: false, IsEmpty: false }))
        {
            CommitText();
            return;
        }

        await OpenSelectedAsync().ConfigureAwait(true);
    }

    private void QueryChanged()
    {
        OnPropertyChanged(nameof(Query));
        OnPropertyChanged(nameof(HasQuery));
        Refilter();
        RefreshSuggestions();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ suggestions

    public ObservableCollection<SuggestionViewModel> Suggestions { get; } = [];

    [ObservableProperty]
    public partial bool IsSuggesting { get; private set; }

    [ObservableProperty]
    public partial string SuggestionHeader { get; private set; } = "";

    [ObservableProperty]
    public partial SuggestionViewModel? SelectedSuggestion { get; private set; }

    /// <summary>The view says when the field has focus; suggestions only show then.</summary>
    public void SetFilterFocused(bool focused)
    {
        _filterFocused = focused;
        if (focused)
        {
            _suggestionsDismissed = false;
        }

        RefreshSuggestions();
    }

    private void RefreshSuggestions()
    {
        string committed = string.Join(' ', Chips.Select(c => c.Text));
        IReadOnlyList<QuerySuggestion> list = _filterFocused && !_suggestionsDismissed ? InboxQuery.Suggest(committed, QueryText, _rows, QueryContext) : [];
        Suggestions.ReplaceWith(list.Select(s => new SuggestionViewModel(s, AcceptSuggestion)));
        string partial = QueryText.Length == 0 || char.IsWhiteSpace(QueryText[^1]) ? "" : InboxQuery.Tokens(QueryText).LastOrDefault() ?? "";
        int colon = partial.IndexOf(':', StringComparison.Ordinal);
        string rest = string.Join(' ', Chips.Select(c => c.Text).Concat(InboxQuery.Tokens(QueryText).SkipLast(partial.Length > 0 ? 1 : 0)));
        SuggestionHeader = colon > 0 && Suggestions.Any(s => !s.IsKey)
            ? $"{partial[..(colon + 1)]}{(rest.Length > 0 ? $" · within {rest}" : "")}"
            : "Filters";
        SelectSuggestion(Suggestions.FirstOrDefault());
        IsSuggesting = Suggestions.Count > 0;
    }

    private void SelectSuggestion(SuggestionViewModel? suggestion)
    {
        foreach (SuggestionViewModel s in Suggestions)
        {
            s.IsSelected = ReferenceEquals(s, suggestion);
        }

        SelectedSuggestion = suggestion;
    }

    public void MoveSuggestion(int delta)
    {
        if (Suggestions.Count == 0)
        {
            return;
        }

        int at = SelectedSuggestion is null ? -1 : Suggestions.IndexOf(SelectedSuggestion);
        SelectSuggestion(Suggestions[Math.Clamp(at + delta, 0, Suggestions.Count - 1)]);
    }

    /// <summary>Tab: the highlighted suggestion replaces the word being typed. A value stays as text so a comma can add another.</summary>
    public bool AcceptSelectedSuggestion()
    {
        if (!IsSuggesting || SelectedSuggestion is not { } suggestion)
        {
            return false;
        }

        AcceptSuggestion(suggestion);
        return true;
    }

    private void AcceptSuggestion(SuggestionViewModel suggestion)
    {
        List<string> words = InboxQuery.Tokens(QueryText).ToList();
        bool replacing = QueryText.Length > 0 && !char.IsWhiteSpace(QueryText[^1]) && words.Count > 0;
        if (replacing)
        {
            words[^1] = suggestion.Insert;
        }
        else
        {
            words.Add(suggestion.Insert);
        }

        SetText(string.Join(' ', words));
        if (!suggestion.IsKey)
        {
            // A chosen value: show it as a chip straight away; a comma typed next would need the text, so keep values
            // as text only while the user is still adding to a key they typed.
            CommitText();
            return;
        }

        _suggestionsDismissed = false;
        QueryChanged();
    }

    // ------------------------------------------------------------------ the list

    /// <summary>Group headers and rows, flattened, in display order.</summary>
    public ObservableCollection<object> Entries { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial InboxRowViewModel? Selected { get; private set; }

    public bool HasSelection => Selected is not null;

    [ObservableProperty]
    public partial InboxInspectorViewModel? Inspector { get; private set; }

    [ObservableProperty]
    public partial int MatchCount { get; private set; }

    [ObservableProperty]
    public partial string ResultLabel { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasNoMatches { get; private set; }

    public ObservableCollection<RelaxationViewModel> Relaxations { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GroupLabel))]
    public partial InboxGroupBy GroupBy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortLabel))]
    public partial InboxSortBy SortBy { get; set; }

    public string GroupLabel => GroupBy switch
    {
        InboxGroupBy.Repository => "Repository",
        InboxGroupBy.None => "None",
        _ => "Whose turn",
    };

    public string SortLabel => SortBy switch
    {
        InboxSortBy.ToRead => "To read ↓",
        InboxSortBy.Changed => "Changed ↓",
        InboxSortBy.Oldest => "Oldest first",
        _ => "Updated ↓",
    };

    partial void OnGroupByChanged(InboxGroupBy value)
    {
        Refilter();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSortByChanged(InboxSortBy value)
    {
        Refilter();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void SetGroup(InboxGroupBy group) => GroupBy = group;

    [RelayCommand]
    private void SetSort(InboxSortBy sort) => SortBy = sort;

    [ObservableProperty]
    public partial string FooterLabel { get; private set; } = "";

    /// <summary>Rebuilds the rows from the sections and local branches, then everything that depends on them.</summary>
    private void RebuildRows()
    {
        List<InboxRow> rows = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (InboxSectionViewModel section in Sections)
        {
            InboxRowSource source = section.Id switch
            {
                "review-requested" => InboxRowSource.Requested,
                "mine" => InboxRowSource.Mine,
                _ => InboxRowSource.Watched,
            };
            foreach (InboxItemViewModel item in section.Items)
            {
                InboxRow row = InboxRow.From(item.Model, source);
                if (seen.Add(row.Key))
                {
                    rows.Add(row);
                }
            }
        }

        rows.AddRange(LocalBranches.Select(l => InboxRow.From(l.Model)));
        _rows = rows;
        RefreshRail();
        Refilter();
        RefreshSuggestions();
    }

    private void Refilter()
    {
        InboxQuery query = ParsedQuery;
        QueryContext context = QueryContext;
        List<InboxRow> matched = new();
        List<InboxRow> unknown = new();
        foreach (InboxRow row in _rows)
        {
            switch (query.Match(row, context))
            {
                case QueryMatch.Yes:
                    matched.Add(row);
                    break;
                case QueryMatch.Unknown:
                    unknown.Add(row);
                    break;
            }
        }

        List<string> words = query.Words.ToList();
        string? keep = Selected?.Row.Key;
        List<object> entries = new();
        List<InboxRowViewModel> rows = new();
        void AddGroup(string title, IEnumerable<InboxRow> members, string? hint = null, string? countLabel = null)
        {
            List<InboxRow> list = members.ToList();
            if (list.Count == 0)
            {
                return;
            }

            InboxGroupViewModel header = new(title, countLabel ?? list.Count.ToString(CultureInfo.InvariantCulture), hint ?? "", _collapsed.Contains(title), ToggleGroup);
            entries.Add(header);
            if (header.IsCollapsed)
            {
                return;
            }

            foreach (InboxRow row in list)
            {
                InboxRowViewModel vm = new(row, words, context.Now, unknown.Contains(row), SelectRow, OpenRowAsync);
                entries.Add(vm);
                rows.Add(vm);
            }
        }

        List<InboxRow> sorted = Sort(matched).ToList();
        switch (GroupBy)
        {
            case InboxGroupBy.Repository:
                foreach (IGrouping<string, InboxRow> group in sorted.GroupBy(r => r.Repository, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                {
                    int inRepo = _rows.Count(r => r.Repository.Equals(group.Key, StringComparison.OrdinalIgnoreCase));
                    AddGroup(group.Key, group, countLabel: inRepo == group.Count() ? null : string.Create(CultureInfo.InvariantCulture, $"{group.Count()} of {inRepo}"));
                }

                break;
            case InboxGroupBy.None:
                AddGroup("All", sorted);
                break;
            default:
                AddGroup("Review requested", sorted.Where(r => r.Source == InboxRowSource.Requested));
                AddGroup("Mine", sorted.Where(r => r.Source == InboxRowSource.Mine));
                AddGroup("Watched", sorted.Where(r => r.Source == InboxRowSource.Watched));
                AddGroup("Local branches", sorted.Where(r => r.Source == InboxRowSource.Local));
                break;
        }

        if (unknown.Count > 0)
        {
            string terms = string.Join(", ", query.Terms.Where(t => unknown.Any(r => InboxQuery.Match(t, r, context) == QueryMatch.Unknown)));
            AddGroup("Can't tell yet", Sort(unknown), $"Not analysed, so {terms} can't be checked. Open one to analyse it.");
        }

        Entries.ReplaceWith(entries);
        MatchCount = matched.Count;
        int total = _rows.Count;
        ResultLabel = query.IsEmpty
            ? string.Create(CultureInfo.InvariantCulture, $"{total} {(total == 1 ? "item" : "items")}")
            : string.Create(CultureInfo.InvariantCulture, $"{matched.Count} of {total}{(unknown.Count > 0 ? $" · {unknown.Count} can't tell yet" : "")}");
        FooterLabel = string.Create(CultureInfo.InvariantCulture, $"{matched.Count} of {total} shown");
        HasNoMatches = total > 0 && matched.Count == 0 && unknown.Count == 0;
        Relaxations.ReplaceWith(HasNoMatches
            ? query.Relaxations(_rows, context).Select(r => new RelaxationViewModel($"− {r.Term}", r.Count, () => SetQuery(query.Without(r.Term).ToString())))
            : []);

        SelectRow(rows.FirstOrDefault(r => r.Row.Key == keep) ?? rows.FirstOrDefault());
        foreach (RailItemViewModel item in BuiltInViews.Concat(SavedViews).Concat(Repositories))
        {
            item.IsCurrent = SameQuery(item.Query, Query);
        }

        foreach (FacetViewModel facet in Facets)
        {
            facet.Update(query);
        }

        OnPropertyChanged(nameof(UnreadOnly));
        OnPropertyChanged(nameof(FlaggedOnly));
        OnPropertyChanged(nameof(HideBots));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ParsedQuery));
    }

    private IEnumerable<InboxRow> Sort(IEnumerable<InboxRow> rows) => SortBy switch
    {
        InboxSortBy.ToRead => rows.OrderByDescending(r => r.Analysed).ThenByDescending(r => r.Analysed ? r.Progress.ToReadLines : r.ChangedLines),
        InboxSortBy.Changed => rows.OrderByDescending(r => r.ChangedLines),
        InboxSortBy.Oldest => rows.OrderBy(r => r.Updated),
        _ => rows.OrderByDescending(r => r.Updated),
    };

    private static bool SameQuery(string a, string b) =>
        string.Equals(InboxQuery.Parse(a).ToString(), InboxQuery.Parse(b).ToString(), StringComparison.OrdinalIgnoreCase);

    private void ToggleGroup(InboxGroupViewModel group)
    {
        if (!_collapsed.Remove(group.Title))
        {
            _collapsed.Add(group.Title);
        }

        Refilter();
    }

    public IEnumerable<InboxRowViewModel> VisibleRows => Entries.OfType<InboxRowViewModel>();

    private void SelectRow(InboxRowViewModel? row)
    {
        if (Selected is { } old)
        {
            old.IsSelected = false;
        }

        if (row is not null)
        {
            row.IsSelected = true;
        }

        Selected = row;
        Inspector = row is null ? null : new InboxInspectorViewModel(row.Row, ParsedQuery, QueryContext, OpenRowAtSliceAsync);
        _ = PrepareAsync(row);
    }

    /// <summary>How long a selection has to stay put before the engine warms it: J/K through the list warms nothing.</summary>
    internal static TimeSpan PrepareDelay { get; set; } = TimeSpan.FromMilliseconds(350);

    private CancellationTokenSource? _prepare;

    /// <summary>The selected pull request is the likeliest to be opened: the engine fetches it ahead, so the click is quicker.</summary>
    private async Task PrepareAsync(InboxRowViewModel? row)
    {
#pragma warning disable CA1849 // Cancel (not CancelAsync) on purpose: the cancellation callbacks run now, on this thread, before the next load starts.
        _prepare?.Cancel();
        _prepare?.Dispose();
#pragma warning restore CA1849
        _prepare = null;
        if (row?.Row is not { Local: null } selected || !PullRequestKey.TryParse(selected.Reference, out PullRequestKey? key))
        {
            return;
        }

        CancellationTokenSource cts = _prepare = new CancellationTokenSource();
        try
        {
            await Task.Delay(PrepareDelay, cts.Token).ConfigureAwait(true);
            await _source.PreparePullRequestAsync(
                new PullRequestRef { Owner = key.Repository.Owner, Name = key.Repository.Name, Number = key.Number },
                cts.Token).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is OperationCanceledException or Grpc.Core.RpcException or EngineUnavailableException)
        {
            // Best effort: the open does the fetch itself.
        }
    }

    /// <summary>J / K and the arrow keys.</summary>
    public void MoveSelection(int delta)
    {
        List<InboxRowViewModel> rows = VisibleRows.ToList();
        if (rows.Count == 0)
        {
            return;
        }

        int at = Selected is null ? -1 : rows.IndexOf(Selected);
        SelectRow(rows[Math.Clamp(at < 0 && delta < 0 ? 0 : at + delta, 0, rows.Count - 1)]);
    }

    [RelayCommand]
    private Task OpenSelectedAsync() => Selected is { } row ? OpenRowAsync(row) : Task.CompletedTask;

    /// <summary>1–9: open the selected row at that slice.</summary>
    public Task OpenSelectedAtSliceAsync(int number) =>
        Inspector is { } inspector && number >= 1 && number <= inspector.Slices.Count ? OpenRowAtSliceAsync(inspector.Slices[number - 1]) : Task.CompletedTask;

    private Task OpenRowAsync(InboxRowViewModel row) => OpenRowAt(row.Row, null);

    private Task OpenRowAtSliceAsync(InspectorSliceViewModel slice) => Selected is { } row ? OpenRowAt(row.Row, slice.Id) : Task.CompletedTask;

    private Task OpenRowAt(InboxRow row, string? sliceId)
    {
        if (_openRow is not null)
        {
            return _openRow(row, sliceId);
        }

        return row.Local is { } local ? _openLocal?.Invoke(local.Ref) ?? Task.CompletedTask : _open(row.Reference);
    }

    // ------------------------------------------------------------------ the rail

    public ObservableCollection<RailItemViewModel> BuiltInViews { get; } = [];

    public ObservableCollection<RailItemViewModel> SavedViews { get; } = [];

    public ObservableCollection<RailItemViewModel> Repositories { get; } = [];

    [RelayCommand]
    private void ApplyRail(RailItemViewModel? item)
    {
        if (item is not null)
        {
            SetQuery(item.Query);
        }
    }

    private void RefreshRail()
    {
        QueryContext context = QueryContext;
        RailItemViewModel Item(string name, string query, bool saved = false, string tip = "")
        {
            InboxQuery parsed = InboxQuery.Parse(query);
            List<InboxRow> matching = _rows.Where(r => parsed.Match(r, context) == QueryMatch.Yes).ToList();
            return new RailItemViewModel(name, query, matching.Count, matching.Any(r => r.Unread), saved, tip) { IsCurrent = SameQuery(query, Query) };
        }

        BuiltInViews.ReplaceWith(BuiltIn.Select(b => Item(b.Name, b.Query)));
        SavedViews.ReplaceWith(_savedViews.Select(v => Item(v.Name, v.Query, saved: true, tip: v.Query)));
        List<string> repos = _rows.Where(r => r.Source != InboxRowSource.Local).Select(r => r.Repository).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Dictionary<string, int> names = repos.GroupBy(r => r[(r.IndexOf('/', StringComparison.Ordinal) + 1)..], StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        Repositories.ReplaceWith(repos
            .Select(r => (Full: r, Name: r[(r.IndexOf('/', StringComparison.Ordinal) + 1)..]))
            .Select(r => Item(names[r.Name] > 1 ? r.Full : r.Name, $"repo:{r.Full}", tip: r.Full))
            .OrderByDescending(i => i.Count).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase));
        OnPropertyChanged(nameof(HasSavedViews));
    }

    public bool HasSavedViews => SavedViews.Count > 0;

    // ------------------------------------------------------------------ facets and toggles

    public ObservableCollection<FacetViewModel> Facets { get; } = [];

    private void CreateFacets()
    {
        if (Facets.Count > 0)
        {
            return;
        }

        foreach ((string key, string title) in new[] { ("repo", "Repository"), ("author", "Author"), ("checks", "Checks"), ("review", "Review"), ("toread", "To read"), ("updated", "Updated") })
        {
            Facets.Add(new FacetViewModel(key, title, RefreshFacet, (k, v) => SetQuery(ParsedQuery.Toggle(k, v).ToString())));
        }
    }

    /// <summary>A facet's menu lists the values found in the rows the rest of the query leaves, with counts.</summary>
    private void RefreshFacet(FacetViewModel facet)
    {
        InboxQuery query = ParsedQuery;
        QueryContext context = QueryContext;
        QueryTerm? own = query.Terms.FirstOrDefault(t => t.Key == facet.Key && !t.Negated);
        InboxQuery rest = own is null ? query : query.Without(own);
        List<InboxRow> within = _rows.Where(r => rest.Match(r, context) == QueryMatch.Yes).ToList();
        IReadOnlyList<string> chosen = own?.Values ?? [];
        facet.Options.ReplaceWith(InboxQuery.Candidates(facet.Key, within, context)
            .Select(c => (c.Value, c.Detail, Count: within.Count(r => InboxQuery.Match(new QueryTerm(facet.Key, [c.Value], false), r, context) == QueryMatch.Yes)))
            .Where(c => c.Count > 0 || chosen.Contains(c.Value, StringComparer.OrdinalIgnoreCase))
            .Take(20)
            .Select(c => new FacetOptionViewModel(facet, c.Value, c.Detail, c.Count, chosen.Contains(c.Value, StringComparer.OrdinalIgnoreCase))));
    }

    public bool UnreadOnly
    {
        get => ParsedQuery.Has("is:unread");
        set => ToggleToken("is:unread", value, UnreadOnly);
    }

    public bool FlaggedOnly
    {
        get => ParsedQuery.Has("flags:any");
        set => ToggleToken("flags:any", value, FlaggedOnly);
    }

    public bool HideBots
    {
        get => ParsedQuery.Has("-is:bot");
        set => ToggleToken("-is:bot", value, HideBots);
    }

    private void ToggleToken(string token, bool wanted, bool current)
    {
        if (wanted != current)
        {
            SetQuery(ParsedQuery.ToggleToken(token).ToString());
        }
    }

    // ------------------------------------------------------------------ saved views

    [ObservableProperty]
    public partial bool IsSaveViewOpen { get; private set; }

    [ObservableProperty]
    public partial string SaveViewName { get; set; } = "";

    [ObservableProperty]
    public partial string? SaveViewError { get; private set; }

    [ObservableProperty]
    public partial string SaveViewTitle { get; private set; } = "Save view";

    [ObservableProperty]
    public partial string? Notice { get; private set; }

    /// <summary>Ctrl+S: name the current query.</summary>
    [RelayCommand]
    private void OpenSaveView()
    {
        if (!HasQuery)
        {
            Notice = "Filter something first; an empty query is “All followed”.";
            return;
        }

        _renaming = null;
        SaveViewTitle = "Save view";
        SaveViewName = SuggestName(ParsedQuery);
        SaveViewError = null;
        IsSaveViewOpen = true;
    }

    [RelayCommand]
    private void RenameView(RailItemViewModel? item)
    {
        if (item is not { IsSaved: true })
        {
            return;
        }

        _renaming = item;
        SaveViewTitle = "Rename view";
        SaveViewName = item.Name;
        SaveViewError = null;
        IsSaveViewOpen = true;
    }

    [RelayCommand]
    private void CancelSaveView() => IsSaveViewOpen = false;

    [RelayCommand]
    private async Task ConfirmSaveViewAsync()
    {
        string name = SaveViewName.Trim();
        if (name.Length == 0)
        {
            SaveViewError = "Give the view a name.";
            return;
        }

        List<SavedInboxView> views = _savedViews.Select(v => v.Clone()).ToList();
        if (_renaming is { } renaming)
        {
            if (views.Any(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && !v.Name.Equals(renaming.Name, StringComparison.OrdinalIgnoreCase)))
            {
                SaveViewError = $"There is already a view called “{name}”.";
                return;
            }

            views.Single(v => v.Name.Equals(renaming.Name, StringComparison.OrdinalIgnoreCase)).Name = name;
        }
        else if (views.FirstOrDefault(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } same)
        {
            same.Query = Query;
        }
        else
        {
            views.Add(new SavedInboxView { Name = name, Query = Query });
        }

        if (await StoreViewsAsync(views).ConfigureAwait(true))
        {
            IsSaveViewOpen = false;
            Notice = _renaming is null ? $"Saved as “{name}”." : $"Renamed to “{name}”.";
        }
    }

    [RelayCommand]
    private async Task UpdateViewAsync(RailItemViewModel? item)
    {
        if (item is not { IsSaved: true } || !HasQuery)
        {
            return;
        }

        List<SavedInboxView> views = _savedViews.Select(v => v.Clone()).ToList();
        views.Single(v => v.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase)).Query = Query;
        if (await StoreViewsAsync(views).ConfigureAwait(true))
        {
            Notice = $"“{item.Name}” now uses this filter.";
        }
    }

    [RelayCommand]
    private async Task DeleteViewAsync(RailItemViewModel? item)
    {
        if (item is not { IsSaved: true })
        {
            return;
        }

        if (await StoreViewsAsync([.. _savedViews.Where(v => !v.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase)).Select(v => v.Clone())]).ConfigureAwait(true))
        {
            Notice = $"Deleted “{item.Name}”.";
        }
    }

    [RelayCommand]
    private void DismissNotice() => Notice = null;

    /// <summary>Saved views live in the engine's inbox settings; the watched repositories go back unchanged.</summary>
    private async Task<bool> StoreViewsAsync(List<SavedInboxView> views)
    {
        try
        {
            InboxSettings current = await _source.GetInboxSettingsAsync(CancellationToken.None).ConfigureAwait(true);
            InboxSettings update = new();
            update.WatchedRepositories.AddRange(current.WatchedRepositories);
            update.SavedViews.AddRange(views);
            InboxSettings saved = await _source.UpdateInboxSettingsAsync(update, CancellationToken.None).ConfigureAwait(true);
            ApplySavedViews(saved);
            return true;
        }
        catch (RpcException ex)
        {
            SaveViewError = ex.Status.Detail;
            Notice = ex.Status.Detail;
            return false;
        }
        catch (EngineUnavailableException ex)
        {
            SaveViewError = ex.Message;
            Notice = ex.Message;
            return false;
        }
    }

    public async Task LoadSavedViewsAsync()
    {
        try
        {
            ApplySavedViews(await _source.GetInboxSettingsAsync(CancellationToken.None).ConfigureAwait(true));
        }
        catch (RpcException)
        {
            // The rail just has no saved views; the inbox itself still works.
        }
        catch (EngineUnavailableException)
        {
        }
    }

    private void ApplySavedViews(InboxSettings settings)
    {
        _savedViews.Clear();
        _savedViews.AddRange(settings.SavedViews.Select(v => v.Clone()));
        RefreshRail();
    }

    /// <summary>A starting name: the free text, else the first chip's values.</summary>
    private static string SuggestName(InboxQuery query)
    {
        List<string> words = query.Words.ToList();
        if (words.Count > 0)
        {
            return CultureInfo.CurrentCulture.TextInfo.ToTitleCase(string.Join(' ', words));
        }

        QueryTerm? first = query.Terms.FirstOrDefault(t => !t.IsText && !t.IsEmpty);
        return first is null ? "" : $"{(first.Negated ? "Not " : "")}{first.Key}: {string.Join(", ", first.Values)}";
    }
}

// ====================================================================== row-level view models

public sealed partial class QueryChipViewModel(QueryTerm term, Action<QueryChipViewModel> remove)
{
    public QueryTerm Term { get; } = term;

    public string Text => Term.ToString();

    /// <summary>"repo:" or "-author:".</summary>
    public string KeyText => $"{(Term.Negated ? "-" : "")}{Term.Key}:";

    public string ValueText => string.Join(',', Term.Values);

    [RelayCommand]
    public void Remove() => remove(this);
}

public sealed partial class SuggestionViewModel(QuerySuggestion suggestion, Action<SuggestionViewModel> accept) : ObservableObject
{
    public string Insert => suggestion.Insert;

    public string Label => suggestion.Label;

    public string Detail => suggestion.Detail;

    public bool IsKey => suggestion.IsKey;

    public string CountLabel => suggestion.Count is { } n ? n.ToString(CultureInfo.InvariantCulture) : "";

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [RelayCommand]
    private void Accept() => accept(this);
}

public sealed partial class RailItemViewModel(string name, string query, int count, bool hasUnread, bool isSaved, string tip) : ObservableObject
{
    public string Name => name;

    public string Query => query;

    public int Count => count;

    public string CountLabel => count.ToString(CultureInfo.InvariantCulture);

    public bool HasUnread => hasUnread;

    public bool IsSaved => isSaved;

    public string? Tip => tip.Length == 0 ? null : tip;

    [ObservableProperty]
    public partial bool IsCurrent { get; set; }
}

public sealed partial class FacetViewModel(string key, string title, Action<FacetViewModel> refresh, Action<string, string> toggle) : ObservableObject
{
    public string Key => key;

    public string Title => title;

    public ObservableCollection<FacetOptionViewModel> Options { get; } = [];

    [ObservableProperty]
    public partial bool IsActive { get; private set; }

    /// <summary>"shop", or "2" when several values are chosen.</summary>
    [ObservableProperty]
    public partial string ValueLabel { get; private set; } = "";

    public void Update(InboxQuery query)
    {
        QueryTerm? term = query.Terms.FirstOrDefault(t => t.Key == Key && !t.Negated && !t.IsEmpty);
        IsActive = term is not null;
        ValueLabel = term is null ? "" : term.Values.Count == 1 ? term.Values[0] : term.Values.Count.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Called when the menu opens.</summary>
    [RelayCommand]
    public void Refresh() => refresh(this);

    internal void Toggle(string value) => toggle(Key, value);
}

public sealed partial class FacetOptionViewModel(FacetViewModel facet, string value, string detail, int count, bool isChecked) : ObservableObject
{
    public string Value => value;

    public string Detail => detail;

    public string CountLabel => count.ToString(CultureInfo.InvariantCulture);

    public bool IsChecked => isChecked;

    [RelayCommand]
    private void Toggle() => facet.Toggle(value);
}

public sealed partial class RelaxationViewModel(string label, int count, Action apply)
{
    public string Label => string.Create(CultureInfo.InvariantCulture, $"{label} · {count}");

    [RelayCommand]
    private void Apply() => apply();
}

public sealed partial class InboxGroupViewModel(string title, string countLabel, string hint, bool isCollapsed, Action<InboxGroupViewModel> toggle)
{
    public string Title => title;

    public string CountLabel => countLabel;

    public string Hint => hint;

    public bool HasHint => hint.Length > 0;

    public bool IsCollapsed => isCollapsed;

    public string Chevron => isCollapsed ? "▸" : "▾";

    [RelayCommand]
    private void Toggle() => toggle(this);
}
