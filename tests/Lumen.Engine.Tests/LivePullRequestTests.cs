using Grpc.Core;
using Grpc.Net.Client;
using Lumen.Contracts;
using Lumen.Domain;
using Microsoft.AspNetCore.Builder;
using Xunit.Abstractions;

namespace Lumen.Engine.Tests;

/// <summary>
/// Opt-in smoke test against real GitHub and git. Set LUMEN_LIVE_PR to a pull request (e.g.
/// "owner/repo#58"); uses the gh CLI token. Read-only: never posts comments.
/// </summary>
public sealed class LivePullRequestTests(ITestOutputHelper output)
{
    [Fact]
    public async Task LoadsAndAnalysesRealPullRequest()
    {
        if (!PullRequestKey.TryParse(Environment.GetEnvironmentVariable("LUMEN_LIVE_PR"), out PullRequestKey? key))
        {
            return;
        }

        string pipe = $"lumen-live-{Guid.NewGuid():N}";
        string dataDir = Environment.GetEnvironmentVariable("LUMEN_LIVE_DATA_DIR") ?? Path.Combine(Path.GetTempPath(), "lumen-live");
        await using WebApplication engine = EngineHost.Build(new EngineOptions { PipeName = pipe, DataDirectory = dataDir });
        await engine.StartAsync();

        using GrpcChannel channel = EngineEndpoint.CreateChannel(pipe);
        ReviewEngine.ReviewEngineClient client = new ReviewEngine.ReviewEngineClient(channel);
        using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        DateTime started = DateTime.UtcNow;

        using AsyncServerStreamingCall<PullRequestEvent> call = client.WatchPullRequest(
            new WatchPullRequestRequest
            {
                PullRequest = new PullRequestRef { Owner = key.Repository.Owner, Name = key.Repository.Name, Number = key.Number },
            },
            cancellationToken: cts.Token);

        await foreach (PullRequestEvent evt in call.ResponseStream.ReadAllAsync(cts.Token))
        {
            double t = (DateTime.UtcNow - started).TotalMilliseconds;
            switch (evt.EventCase)
            {
                case PullRequestEvent.EventOneofCase.Progress:
                    output.WriteLine($"{t,7:0} ms  {evt.Progress.Message}");
                    break;
                case PullRequestEvent.EventOneofCase.Snapshot:
                    output.WriteLine($"{t,7:0} ms  snapshot: {evt.Snapshot.Title} ({evt.Snapshot.Files.Count} files, viewer {evt.Snapshot.ViewerLogin})");
                    break;
                case PullRequestEvent.EventOneofCase.SlicesReady:
                    output.WriteLine($"{t,7:0} ms  slices: {evt.SlicesReady.Slices.Count}{(evt.SlicesReady.FellBack ? " (fell back: " + evt.SlicesReady.FallbackReason + ")" : "")}");
                    break;
                case PullRequestEvent.EventOneofCase.FlagsReady:
                    output.WriteLine($"{t,7:0} ms  flags: {evt.FlagsReady.Flags.Count}");
                    break;
                case PullRequestEvent.EventOneofCase.Complete:
                    output.WriteLine($"{t,7:0} ms  complete");
                    return;
                case PullRequestEvent.EventOneofCase.Failed:
                    Assert.Fail(evt.Failed.Message);
                    break;
            }
        }

        await engine.StopAsync();
    }
}
