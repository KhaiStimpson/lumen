using Grpc.Core;
using Grpc.Net.Client;
using Lumen.Contracts;
using Lumen.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lumen.Engine.Tests;

/// <summary>Triage acknowledgement through the real engine: stored per pull request like dismissals.</summary>
public sealed class EngineTriageTests : IAsyncLifetime
{
    private static readonly PullRequestRef Pr = new() { Owner = "acme", Name = "billing", Number = 42 };

    private readonly EngineSession _engine = new();

    private static readonly string GroupId = Lumen.Triage.TriagePipeline.IdFor("rename:Foo>Bar");

    public async ValueTask InitializeAsync() => await _engine.StartAsync(workspace: _engine.WorkerWorkspace(), configure: services => services.Replace(ServiceDescriptor.Singleton<ITriageStore>(new CannedTriage())));

    public ValueTask DisposeAsync() => _engine.DisposeAsync();

    [Fact]
    public async Task CachedTriageIsServedWithItsFoldsAndGroups()
    {
        ReviewEngine.ReviewEngineClient client = _engine.Client;

        TriageReady ready = await TriageAsync(client, refresh: false);

        Contracts.TriageGroup group = Assert.Single(ready.Groups);
        Assert.Equal((GroupId, 1, 2), (group.Id, group.MemberCount, group.ChangedLines));
        Contracts.HunkTriage hunk = Assert.Single(ready.Hunks);
        Assert.Equal(Contracts.FoldKind.Mechanical, hunk.Fold);
        Assert.Equal(2, ready.Summary.MechanicalLines);
        Assert.Equal(0, ready.Summary.OpenLines);
    }

    private static async Task<TriageReady> TriageAsync(ReviewEngine.ReviewEngineClient client, bool refresh)
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(30));
        using AsyncServerStreamingCall<PullRequestEvent> call = client.WatchPullRequest(new WatchPullRequestRequest { PullRequest = Pr, Refresh = refresh }, cancellationToken: cts.Token);
        TriageReady? ready = null;
        await foreach (PullRequestEvent evt in call.ResponseStream.ReadAllAsync(cts.Token))
        {
            ready = evt.TriageReady ?? ready;
            if (evt.Complete is not null || evt.Failed is not null)
            {
                break;
            }
        }

        return ready ?? throw new InvalidOperationException("No TriageReady before completion.");
    }

    /// <summary>Serves one rename group for the scenario's head, as if it had been computed and cached earlier.</summary>
    private sealed class CannedTriage : ITriageStore
    {
        public Task<TriageResult?> FindTriageAsync(ReviewTarget key, string headSha, string version, CancellationToken cancellationToken)
        {
            Domain.HunkTriage hunk = new()
            {
                Path = WorkerScenario.NewWorkerPath,
                NewStart = 1,
                NewEnd = 2,
                Class = Domain.ChangeClass.Rename,
                Fold = Domain.FoldKind.Mechanical,
                Reasons = ["pure rename `Foo`→`Bar`"],
                ChangedLines = 2,
                GroupId = GroupId,
            };
            return Task.FromResult<TriageResult?>(new TriageResult(
                [hunk],
                [new Domain.TriageGroup { Id = GroupId, Class = Domain.ChangeClass.Rename, Title = "Renamed `Foo`→`Bar`", Members = [hunk] }]));
        }

        public Task SaveTriageAsync(ReviewTarget key, string headSha, string version, TriageResult result, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
