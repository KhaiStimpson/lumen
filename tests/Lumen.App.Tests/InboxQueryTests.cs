using Lumen.App.ViewModels;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>The inbox filter language (README, Inbox filters) on hand-made rows.</summary>
public sealed class InboxQueryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private static readonly QueryContext Context = new("khai", Now);

    private static InboxRow Row(
        string repo,
        int number,
        string title,
        string author = "sam",
        InboxRowSource source = InboxRowSource.Watched,
        InboxCheckState checks = InboxCheckState.Success,
        InboxReviewState review = InboxReviewState.Awaiting,
        int changed = 100,
        ReviewProgress? progress = null,
        bool unread = false,
        double daysAgo = 1) => new()
        {
            Key = $"{repo}#{number}",
            Reference = $"{repo}#{number}",
            Source = source,
            Title = title,
            Number = number,
            Repository = repo,
            Author = author,
            Checks = checks,
            Review = review,
            ChangedLines = changed,
            Progress = progress ?? new ReviewProgress { ChangedLines = changed },
            Unread = unread,
            Updated = Now.AddDays(-daysAgo),
        };

    private static ReviewProgress Analysed(int toRead, params string[] paths)
    {
        ReviewProgress progress = new() { Analysed = true, ToReadLines = toRead };
        progress.Paths.AddRange(paths);
        progress.Slices.Add(new ProgressSlice { Id = "s1", Title = "Contacts / Upload page", OpenLines = toRead, Files = paths.Length });
        return progress;
    }

    private static readonly InboxRow Enrichment = Row("acme/crm", 58, "Contact data enrichment", "khai", InboxRowSource.Requested, InboxCheckState.Failure, changed: 19820,
        progress: WithFlag(Analysed(3879, "src/Crm/Pages/Contacts/Enrich.cshtml"), FlagKind.RawSql), unread: true, daysAgo: 11);
    private static readonly InboxRow Merge = Row("acme/crm", 66, "Merge duplicate contacts on import", "priya", InboxRowSource.Requested, InboxCheckState.Pending,
        changed: 1380, progress: Analysed(412, "src/Crm/Services/ContactMergeService.cs"), daysAgo: 2);
    private static readonly InboxRow Bump = Row("acme/crm", 70, "Bump Npgsql to 9.0.3", "dependabot[bot]", changed: 24, daysAgo: 1);
    private static readonly InboxRow Portal = Row("acme/orders-portal", 214, "Show the customer contact on the order page", "lena", checks: InboxCheckState.Failure, changed: 540);
    private static readonly InboxRow Billing = Row("acme/billing", 9, "Retire the SMS gateway", "dana", checks: InboxCheckState.None, review: InboxReviewState.ChangesRequested, changed: 445, daysAgo: 60);

    private static readonly IReadOnlyList<InboxRow> Rows = [Enrichment, Merge, Bump, Portal, Billing];

    private static ReviewProgress WithFlag(ReviewProgress progress, FlagKind kind)
    {
        progress.Flags.Add(new ProgressFlag { Kind = kind, Message = "string-built SQL", Path = "src/Crm/Data/Sql.cs", Line = 12 });
        return progress;
    }

    private static List<int> Numbers(string query) =>
        [.. Rows.Where(r => InboxQuery.Parse(query).Match(r, Context) == QueryMatch.Yes).Select(r => r.Number)];

    [Fact]
    public void FreeTextMatchesTitleRepositoryAuthorAndNumberEveryWordMust()
    {
        Assert.Equal([58, 66, 214], Numbers("contact"));
        Assert.Equal([66], Numbers("contact merge"));
        Assert.Equal([214], Numbers("#214"));
        Assert.Equal([214], Numbers("orders-portal"));
        Assert.Equal([9], Numbers("\"SMS gateway\""));
    }

    [Fact]
    public void KeysCombineWithAndCommasWithOrAndAMinusExcludes()
    {
        Assert.Equal([58, 66, 70], Numbers("repo:crm"));
        Assert.Equal([58, 66, 70, 214], Numbers("repo:crm,acme/orders-portal"));
        Assert.Equal([58, 66, 214], Numbers("repo:crm,orders-portal -author:dependabot[bot] checks:failing,pending"));
        Assert.Equal([58, 66, 214], Numbers("repo:crm,orders-portal -is:bot checks:failing,pending contact"));
        Assert.Equal([58, 66, 70, 214, 9], Numbers("repo:acme/*"));
        Assert.Equal([58], Numbers("author:me"));
        Assert.Equal([9], Numbers("review:changes"));
        Assert.Equal([9], Numbers("checks:none"));
        Assert.Equal([58, 66], Numbers("is:requested"));
        Assert.Equal([58], Numbers("is:unread"));
    }

    [Fact]
    public void SizesAndAgesCompare()
    {
        Assert.Equal([70, 9], Numbers("changed:<500"));
        Assert.Equal([58, 66], Numbers("changed:>=1000"));
        Assert.Equal([66, 214], Numbers("changed:500..2000"));
        Assert.Equal([58, 66, 70, 214], Numbers("updated:<30d"));
        Assert.Equal([9], Numbers("updated:>30d"));
    }

    [Theory]
    [InlineData("NaNd")]
    [InlineData("<NaNh")]
    [InlineData("1e10d")]
    [InlineData(">1e10w")]
    [InlineData("Infinityd")]
    [InlineData("-Infinityd")]
    [InlineData("1e300h")]
    [InlineData("1e300m")]
    [InlineData("-1e300m")]
    public void AnAgeTooLargeOrNotANumberMatchesNothingRatherThanThrowing(string spec)
    {
        Assert.False(InboxQuery.Within(spec, TimeSpan.FromDays(1)));
        Assert.Empty(Numbers($"updated:{spec}"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    public void TogglingATokenThatIsNotATermLeavesTheQueryAsItWas(string token)
    {
        InboxQuery query = InboxQuery.Parse("contact -is:bot");

        Assert.Same(query, query.ToggleToken(token));
    }

    [Fact]
    public void AnalysisTermsCantJudgeUnanalysedRowsAndSayUnknownInsteadOfNo()
    {
        InboxQuery query = InboxQuery.Parse("toread:<500");
        Assert.Equal(QueryMatch.Yes, query.Match(Merge, Context));
        Assert.Equal(QueryMatch.No, query.Match(Enrichment, Context));
        Assert.Equal(QueryMatch.Unknown, query.Match(Portal, Context));
        Assert.Equal(QueryMatch.Unknown, InboxQuery.Parse("-toread:<500").Match(Portal, Context));

        Assert.Equal([58], Numbers("flags:any"));
        Assert.Equal([58], Numbers("flags:raw-sql"));
        Assert.Equal([66], Numbers("touches:ContactMerge"));
        Assert.Equal([58, 66], Numbers("touches:Upload"));
        Assert.Equal(QueryMatch.No, InboxQuery.Parse("touches:x checks:none").Match(Merge, Context));
    }

    [Fact]
    public void UnknownKeysAndPathsStayFreeText()
    {
        InboxQuery query = InboxQuery.Parse(@"C:\work\shop color:red");
        Assert.All(query.Terms, t => Assert.True(t.IsText));
        Assert.Equal(@"C:\work\shop color:red", query.ToString());
    }

    [Fact]
    public void ToggleAddsAndRemovesValuesAndTokens()
    {
        InboxQuery query = InboxQuery.Parse("checks:failing contact");
        Assert.Equal("checks:failing,pending contact", query.Toggle("checks", "pending").ToString());
        Assert.Equal("contact", query.Toggle("checks", "failing").ToString());
        Assert.Equal("checks:failing contact repo:crm", query.Toggle("repo", "crm").ToString());
        Assert.Equal("checks:failing contact -is:bot", query.ToggleToken("-is:bot").ToString());
        Assert.True(query.ToggleToken("-is:bot").Has("-is:bot"));
        Assert.Equal("checks:failing contact", query.ToggleToken("-is:bot").ToggleToken("-is:bot").ToString());
    }

    [Fact]
    public void SuggestionsOfferKeysThenValuesWithTheCountTheyWouldLeave()
    {
        IReadOnlyList<QuerySuggestion> keys = InboxQuery.Suggest("", "ch", Rows, Context);
        Assert.Equal(["checks:", "changed:"], keys.Where(s => s.IsKey).Select(s => s.Insert));

        IReadOnlyList<QuerySuggestion> values = InboxQuery.Suggest("repo:crm", "checks:", Rows, Context);
        Assert.Equal([("checks:failing", 1), ("checks:pending", 1), ("checks:passing", 1)], values.Select(s => (s.Insert, s.Count!.Value)));

        // A second value is OR: the count is what the term with both would leave.
        IReadOnlyList<QuerySuggestion> more = InboxQuery.Suggest("repo:crm", "checks:failing,", Rows, Context);
        Assert.Equal([("checks:failing,pending", 2), ("checks:failing,passing", 2)], more.Select(s => (s.Insert, s.Count!.Value)));

        IReadOnlyList<QuerySuggestion> repos = InboxQuery.Suggest("", "-repo:or", Rows, Context);
        Assert.Equal(["-repo:acme/orders-portal"], repos.Select(s => s.Insert));

        IReadOnlyList<QuerySuggestion> direct = InboxQuery.Suggest("", "fail", Rows, Context);
        Assert.Contains(direct, s => s.Insert == "checks:failing" && s.Count == 2);
    }

    [Fact]
    public void AnEmptyResultSaysWhatDroppingEachTermWouldBringBack()
    {
        InboxQuery query = InboxQuery.Parse("repo:billing checks:failing");
        Assert.Empty(Numbers(query.ToString()));

        IReadOnlyList<(QueryTerm Term, int Count)> relax = query.Relaxations(Rows, Context);

        Assert.Equal([("repo:billing", 2), ("checks:failing", 1)], relax.Select(r => (r.Term.ToString(), r.Count)));
    }

    [Fact]
    public void HighlightMarksEveryOccurrenceOfTheWords()
    {
        IReadOnlyList<(string Text, bool Match)> parts = InboxQuery.Highlight("Contact export: contacts", ["contact"]);

        Assert.Equal([("Contact", true), (" export: ", false), ("contact", true), ("s", false)], parts);
        Assert.Equal("“contact”, checks:failing,pending", InboxQuery.Parse("contact checks:failing,pending -is:bot").Explain(Merge, Context).Replace(", -is:bot", "", StringComparison.Ordinal));
    }
}
