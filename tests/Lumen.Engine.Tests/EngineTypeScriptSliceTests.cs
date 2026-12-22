using Grpc.Core;
using Lumen.Contracts;
using Lumen.TestSupport;

namespace Lumen.Engine.Tests;

/// <summary>A change to a React page goes through git, the parse worker and the slicer, and says what could not be read.</summary>
public sealed class EngineTypeScriptSliceTests : IAsyncLifetime
{
    private readonly EngineSession _engine = new();
    private readonly FixtureRepository _repo = FixtureRepository.Create();

    public async ValueTask InitializeAsync() => await _engine.StartAsync();

    public async ValueTask DisposeAsync()
    {
        await _engine.DisposeAsync();
        _repo.Dispose();
    }

    [Fact]
    public async Task APageIsSlicedAndAFileThatCouldNotBeReadIsSaidEveryTime()
    {
        Commit(
            ("web/App.tsx", "import { Routes, Route } from 'react-router-dom';\nimport { Stock } from './Stock';\nexport const App = () => <Routes><Route path=\"/stock\" element={<Stock />} /></Routes>;\n"),
            ("web/Stock.tsx", "import { useStock } from './useStock';\nexport function Stock() { return <p>{useStock()}</p>; }\n"),
            ("web/useStock.ts", "export const useStock = () => fetch('/api/stock');\n"),
            ("web/deep.ts", "const x = " + new string('[', 20_000) + new string(']', 20_000) + ";\n"));

        List<PullRequestEvent> first = await WatchAsync();
        SlicesReady ready = Assert.Single(first, e => e.SlicesReady is not null).SlicesReady;
        Slice page = Assert.Single(ready.Slices, s => s.Title == "Stock");
        Assert.Equal(["web/Stock.tsx", "web/useStock.ts"], page.Files.Select(f => f.Path));
        Assert.Equal("1 TypeScript file could not be read, so its links are missing from these slices.", ready.Notice);

        // Such slices are made again rather than kept, or the file would stay unread for good.
        List<PullRequestEvent> second = await WatchAsync();
        Assert.Contains(second, e => e.Progress is { Message: "Building feature slices: reading the repository…" });
        Assert.Equal(ready.Notice, Assert.Single(second, e => e.SlicesReady is not null).SlicesReady.Notice);
    }

    [Fact]
    public async Task SlicesThatMissNothingSayNothingAndAreKept()
    {
        List<PullRequestEvent> first = await WatchAsync();
        Assert.Equal("", Assert.Single(first, e => e.SlicesReady is not null).SlicesReady.Notice);

        List<PullRequestEvent> second = await WatchAsync();
        Assert.DoesNotContain(second, e => e.Progress is { Message: "Building feature slices: reading the repository…" });
    }

    private void Commit(params (string Path, string Text)[] files)
    {
        _repo.Git("checkout", "-q", FixtureRepository.HeadBranch);
        foreach ((string path, string text) in files)
        {
            string full = Path.Combine(_repo.Root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }

        _repo.Git("add", "-A");
        _repo.Git("commit", "-q", "-m", "Add stock page");
    }

    private async Task<List<PullRequestEvent>> WatchAsync()
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(60));
        using AsyncServerStreamingCall<PullRequestEvent> call = _engine.Client.WatchPullRequest(
            new WatchPullRequestRequest { Refresh = true, Local = new LocalBranchRef { ClonePath = _repo.Root, BaseRef = "main", HeadRef = FixtureRepository.HeadBranch } },
            cancellationToken: cts.Token);
        List<PullRequestEvent> events = [];
        await foreach (PullRequestEvent evt in call.ResponseStream.ReadAllAsync(cts.Token))
        {
            events.Add(evt);
            if (evt.Complete is not null || evt.Failed is not null)
            {
                break;
            }
        }

        return events;
    }
}
