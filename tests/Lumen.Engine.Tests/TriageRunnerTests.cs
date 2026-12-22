using Lumen.Domain;
using Lumen.Engine.Sessions;
using Lumen.Triage;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lumen.Engine.Tests;

public class TriageRunnerTests
{
    private static readonly PullRequestKey Key = new(new RepositoryRef("acme", "billing"), 42);

    private static PullRequestSnapshot Snapshot() => new(
        Key,
        WorkerScenario.BaseSha,
        WorkerScenario.HeadSha,
        WorkerScenario.BaseSha,
        new PullRequestMetadata("t", "a", "open", false, "main", "f", "https://example", null, DateTimeOffset.UnixEpoch),
        ChangedFiles.FromUnifiedDiff("diff --git a/a.cs b/a.cs\nindex 1..2 100644\n--- a/a.cs\n+++ b/a.cs\n@@ -1,1 +1,1 @@\n-class A { }\n+class A {  }\n"),
        []);

    private sealed class MemoryStore : ITriageStore
    {
        public Dictionary<string, TriageResult> Saved { get; } = [];

        public Exception? FailWith { get; init; }

        public Task<TriageResult?> FindTriageAsync(ReviewTarget key, string headSha, string version, CancellationToken cancellationToken) =>
            FailWith is not null ? throw FailWith : Task.FromResult(Saved.GetValueOrDefault($"{headSha}|{version}"));

        public Task SaveTriageAsync(ReviewTarget key, string headSha, string version, TriageResult result, CancellationToken cancellationToken)
        {
            Saved[$"{headSha}|{version}"] = result;
            return Task.CompletedTask;
        }
    }

    private sealed class Checkout(string baseText, string headText) : IPullRequestCheckout
    {
        public int Reads { get; private set; }

        public string RootPath => ".";

        public string BaseSha => WorkerScenario.BaseSha;

        public string HeadSha => WorkerScenario.HeadSha;

        public string MergeBaseSha => WorkerScenario.BaseSha;

        public Task<string> GetDiffAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string?> ReadBaseFileAsync(string path, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult<string?>(baseText);
        }

        public Task<string?> ReadHeadFileAsync(string path, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult<string?>(headText);
        }
    }

    [Fact]
    public async Task ComputesWithSourcesThenServesFromTheStore()
    {
        MemoryStore store = new();
        TriageRunner runner = new(store, NullLogger<TriageRunner>.Instance);
        Checkout checkout = new("class A { }\n", "class A {  }\n");

        TriageResult? first = await runner.RunAsync(Snapshot(), checkout, ReviewSettings.Default, CancellationToken.None);
        int readsAfterFirst = checkout.Reads;
        TriageResult? second = await runner.RunAsync(Snapshot(), checkout, ReviewSettings.Default, CancellationToken.None);

        Assert.Equal(ChangeClass.Formatting, Assert.Single(first!.Hunks).Class);
        Assert.Same(store.Saved.Values.Single(), second);
        Assert.Equal(readsAfterFirst, checkout.Reads);
    }

    [Fact]
    public async Task ChangedMechanicalPathRulesAreADifferentCacheEntry()
    {
        MemoryStore store = new();
        TriageRunner runner = new(store, NullLogger<TriageRunner>.Instance);
        Checkout checkout = new("class A { }\n", "class A {  }\n");

        await runner.RunAsync(Snapshot(), checkout, ReviewSettings.Default, CancellationToken.None);
        await runner.RunAsync(Snapshot(), checkout, ReviewSettings.Default with { MechanicalPaths = ["gen/**"] }, CancellationToken.None);

        Assert.Equal(2, store.Saved.Count);
    }

    [Fact]
    public void ChangedPathRulesAreADifferentEntryForTriageAndSlices()
    {
        ReviewSettings[] settings = [ReviewSettings.Default, new() { SkippedPaths = ["legacy/**"] }, new() { MechanicalPaths = ["legacy/**"] }];
        List<string> versions = [.. settings.Select(s => TriageRunner.VersionFor(s, "base"))];

        Assert.Equal(3, versions.Distinct().Count());
        Assert.Equal(3, versions.Select(v => Review.ReviewAnalysis.CacheKey(new PullRequestTarget(Key), "head", v)).Distinct().Count());
    }

    [Fact]
    public async Task RetargetedPullRequestDoesNotReuseTriageFromADifferentMergeBase()
    {
        MemoryStore store = new();
        TriageRunner runner = new(store, NullLogger<TriageRunner>.Instance);
        Checkout firstCheckout = new("class A { }\n", "class A {  }\n");
        await runner.RunAsync(Snapshot(), firstCheckout, ReviewSettings.Default, CancellationToken.None);

        PullRequestSnapshot retargeted = Snapshot() with { MergeBaseSha = new string('c', 40) };
        Checkout secondCheckout = new("class A { int Value; }\n", "class A {  }\n");
        await runner.RunAsync(retargeted, secondCheckout, ReviewSettings.Default, CancellationToken.None);

        Assert.Equal(2, store.Saved.Count);
        Assert.True(secondCheckout.Reads > 0);
    }

    [Fact]
    public async Task AFailureNeverBreaksTheReview()
    {
        TriageRunner runner = new(new MemoryStore { FailWith = new IOException("disk full") }, NullLogger<TriageRunner>.Instance);

        TriageResult? result = await runner.RunAsync(Snapshot(), new Checkout("", ""), ReviewSettings.Default, CancellationToken.None);

        Assert.Null(result);
    }
}
