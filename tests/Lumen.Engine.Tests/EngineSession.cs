using Grpc.Net.Client;
using Lumen.Contracts;
using Lumen.Domain;
using Lumen.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lumen.Engine.Tests;

/// <summary>The engine on its own pipe and data folder, with GitHub and the secret store replaced, and a client for it.</summary>
internal sealed class EngineSession : IAsyncDisposable
{
    private WebApplication? _engine;
    private GrpcChannel? _channel;

    public string Pipe { get; } = $"lumen-test-{Guid.NewGuid():N}";

    public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), $"lumen-test-{Guid.NewGuid():N}");

    public IServiceProvider Services => _engine!.Services;

    public ReviewEngine.ReviewEngineClient Client => new(_channel!);

    /// <param name="gitHub">What answers for GitHub; an empty <see cref="FakeGitHub"/> when left out.</param>
    /// <param name="workspace">What answers for clones; the real one when left out.</param>
    /// <param name="configure">Further replacements, made last.</param>
    /// <param name="followInterval">How often an open pull request is polled, when a test waits for that.</param>
    public async Task StartAsync(IGitHubClient? gitHub = null, IRepositoryWorkspace? workspace = null, Action<IServiceCollection>? configure = null, TimeSpan? followInterval = null)
    {
        EngineOptions options = new() { PipeName = Pipe, DataDirectory = DataDirectory };
        _engine = EngineHost.Build(
            followInterval is { } interval ? options with { FollowInterval = interval } : options,
            services =>
            {
                services.Replace(ServiceDescriptor.Singleton(gitHub ?? new FakeGitHub()));
                services.Replace(ServiceDescriptor.Singleton<ISecretStore>(new UnavailableSecretStore()));
                if (workspace is not null)
                {
                    services.Replace(ServiceDescriptor.Singleton(workspace));
                }

                configure?.Invoke(services);
            });
        await _engine.StartAsync();
        _channel = EngineEndpoint.CreateChannel(Pipe);
    }

    /// <summary>The recorded worker scenario as a pull request's checkout, for sessions that need no git repository.</summary>
    public FakeWorkspace WorkerWorkspace() => new(WorkerScenario.CreateCheckout(Path.Combine(DataDirectory, "checkout")));

    public async ValueTask DisposeAsync()
    {
        _channel?.Dispose();
        if (_engine is not null)
        {
            await _engine.StopAsync();
            await _engine.DisposeAsync();
        }

        // A write that ended after the store closed can hold the file; closing a store on the same file lets it go.
        // Never ClearAllPools: it closes the connections of the tests running beside this one.
        await new SqliteReviewStore(Path.Combine(DataDirectory, "review.db"), TimeProvider.System).DisposeAsync();
        try
        {
            Directory.Delete(DataDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
