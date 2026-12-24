using Lumen.Contracts;
using Lumen.Domain;
using Lumen.Engine.Hosting;
using Lumen.Engine.Services;
using Lumen.Engine.Sessions;
using Lumen.GitHub;
using Lumen.Repository;
using Lumen.Storage;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Lumen.Engine;

public static class EngineHost
{
    /// <summary>Builds the engine. Tests pass <paramref name="configureServices"/> to swap GitHub, git or storage.</summary>
    public static WebApplication Build(EngineOptions options, Action<IServiceCollection>? configureServices = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            if (OperatingSystem.IsWindows())
            {
                kestrel.ListenNamedPipe(options.PipeName, l => l.Protocols = HttpProtocols.Http2);
            }
            else
            {
                string socket = EngineEndpoint.UnixSocketPath(options.PipeName);
                File.Delete(socket);
                kestrel.ListenUnixSocket(socket, l => l.Protocols = HttpProtocols.Http2);
            }
        });

        IServiceCollection services = builder.Services;
        services.AddSingleton(options);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<EngineWork>();
        services.AddSingleton<ManagedHeap>();
        services.AddSingleton<IdleMemory>();
        services.AddGrpc(o =>
        {
            o.MaxSendMessageSize = 64 * 1024 * 1024;
            o.Interceptors.Add<EngineWorkInterceptor>();
        });

        services.AddSingleton<IGitHubTokenSource, GhCliTokenSource>();
        services.AddHttpClient<IGitHubClient, GitHubRestClient>();
        services.AddSingleton<IRepositoryWorkspace>(sp => new GitRepositoryWorkspace(
            RepositoryWorkspaceOptions.FromTokenSource(sp.GetRequiredService<IGitHubTokenSource>()) with
            {
                CacheRoot = options.DataDirectory,
            }));
        services.AddSingleton(sp => new SqliteReviewStore(Path.Combine(options.DataDirectory, "review.db"), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IReviewStore>(sp => sp.GetRequiredService<SqliteReviewStore>());
        services.AddSingleton<ITriageStore>(sp => sp.GetRequiredService<SqliteReviewStore>());
        services.AddSingleton<IPullRequestVisitStore>(sp => sp.GetRequiredService<SqliteReviewStore>());
        services.AddSingleton<IReviewMarkStore>(sp => sp.GetRequiredService<SqliteReviewStore>());

        services.AddSingleton(_ => EngineSettings.LoadAndDropUnknownKeys(options.DataDirectory));
        services.AddSingleton(sp => new EngineSettingsStore(sp.GetRequiredService<EngineSettings>(), options.DataDirectory));
        services.AddSingleton(sp => new ReviewSettingsStore(sp.GetRequiredService<EngineSettingsStore>(), options.DataDirectory));
        services.AddSingleton<ISecretStore>(_ => OperatingSystem.IsWindows() ? new WindowsCredentialStore() : new UnavailableSecretStore());

        services.AddSingleton<ILocalRepositories>(_ => new GitLocalRepositories(options.DataDirectory));
        services.AddSingleton<TriageRunner>();
        services.AddSingleton(new Review.ReviewAnalysisOptions());
        services.AddSingleton<Review.ReviewAnalysis>();
        services.AddSingleton<Review.Tracking>();
        services.AddSingleton<Review.ReviewProgressReader>();
        services.AddSingleton(new Lumen.Code.Symbols.CodeWorkspaceOptions());
        services.AddSingleton<Symbols.SymbolLoader>();
        services.AddSingleton<PullRequestPrefetcher>();
        services.AddSingleton(new SessionLifetime());
        services.AddSingleton<PullRequestSessionManager>();
        services.AddSingleton<ReviewActions>();
        services.AddSingleton<Inbox.InboxService>();

        if (options.ParentProcessId is { } parent)
        {
            services.AddHostedService(sp => new ParentProcessWatcher(
                parent,
                sp.GetRequiredService<IHostApplicationLifetime>(),
                sp.GetRequiredService<ILogger<ParentProcessWatcher>>()));
        }

        services.AddHostedService<WorktreeCleanup>();
        services.AddHostedService<IdleReviewCleanup>();
        services.AddHostedService(sp => sp.GetRequiredService<IdleMemory>());

        configureServices?.Invoke(services);

        WebApplication app = builder.Build();
        app.MapGrpcService<ReviewEngineService>();

        // Credentials for the removed AI services are deleted once, on start; nothing reads them any more.
        RemovedSecrets.DeleteAll(app.Services.GetRequiredService<ISecretStore>());
        return app;
    }
}
