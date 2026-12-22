using Grpc.Core;
using Lumen.Contracts;
using Lumen.Domain;
using Lumen.Storage;
using Lumen.Triage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lumen.Engine.Tests;

/// <summary>Settings → Files over a real named pipe, and what the engine drops on start (removed AI settings and keys).</summary>
public sealed class EngineReviewSettingsTests : IAsyncDisposable
{
    private readonly EngineSession _engine = new();
    private readonly MemorySecretStore _secrets = new();

    private async Task<ReviewEngine.ReviewEngineClient> StartAsync(bool keepSettings = false)
    {
        await _engine.StartAsync(configure: services =>
        {
            if (!keepSettings)
            {
                services.Replace(ServiceDescriptor.Singleton(new EngineSettings()));
            }

            services.Replace(ServiceDescriptor.Singleton<ISecretStore>(_secrets));
        });
        return _engine.Client;
    }

    public ValueTask DisposeAsync() => _engine.DisposeAsync();

    [Fact]
    public async Task GlobalDefaultsListTheBuiltInMechanicalRules()
    {
        ReviewEngine.ReviewEngineClient client = await StartAsync();

        ReviewSettingsReply reply = await client.GetReviewSettingsAsync(new ReviewSettingsRequest());

        Assert.Empty(reply.Global.MechanicalPaths);
        Assert.Null(reply.Repository);
        Assert.Contains("*.g.cs", reply.BuiltInMechanicalPaths);
        Assert.EndsWith("settings.json", reply.SettingsPath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GlobalChangesAreSavedToSettingsJson()
    {
        ReviewEngine.ReviewEngineClient client = await StartAsync();
        ReviewRules rules = new();
        rules.MechanicalPaths.Add(" src/Generated/** ");
        rules.MechanicalPaths.Add("src/Generated/**");
        rules.SkippedPaths.Add("src/Legacy/");

        ReviewSettingsReply reply = await client.UpdateReviewSettingsAsync(new UpdateReviewSettingsRequest { Rules = rules });

        Assert.Equal(["src/Generated/**"], reply.Global.MechanicalPaths);
        EngineSettings saved = EngineSettings.Load(_engine.DataDirectory);
        Assert.Equal(["src/Generated/**"], saved.Review.MechanicalPaths);
        Assert.Equal(["src/Legacy/"], saved.Review.SkippedPaths);
    }

    [Fact]
    public async Task ARepositoryAddsToTheGlobalLists()
    {
        ReviewEngine.ReviewEngineClient client = await StartAsync();
        ReviewRules global = new();
        global.MechanicalPaths.Add("src/Generated/**");
        await client.UpdateReviewSettingsAsync(new UpdateReviewSettingsRequest { Rules = global });

        ReviewRules own = new();
        own.SkippedPaths.Add("src/Legacy/");
        ReviewSettingsReply reply = await client.UpdateReviewSettingsAsync(new UpdateReviewSettingsRequest { Owner = "northwind", Name = "orders-api", Rules = own });

        string path = Path.Combine(_engine.DataDirectory, "review", "northwind", "orders-api.json");
        Assert.Equal(path, reply.RepositorySettingsPath);
        Assert.True(File.Exists(path));

        ReviewSettingsStore store = _engine.Services.GetRequiredService<ReviewSettingsStore>();
        ReviewSettings resolved = store.Resolve(new RepositoryRef("northwind", "orders-api"));
        Assert.Equal(["src/Generated/**"], resolved.MechanicalPaths);
        Assert.True(resolved.IsSkipped("src/Legacy/Old.cs"));
        Assert.False(store.Resolve(new RepositoryRef("northwind", "billing")).IsSkipped("src/Legacy/Old.cs"));
    }

    [Fact]
    public async Task LocalClonesRunWithTheGlobalSettings()
    {
        ReviewEngine.ReviewEngineClient client = await StartAsync();
        ReviewRules global = new();
        global.MechanicalPaths.Add("src/Generated/**");
        await client.UpdateReviewSettingsAsync(new UpdateReviewSettingsRequest { Rules = global });

        ReviewSettingsStore store = _engine.Services.GetRequiredService<ReviewSettingsStore>();
        LocalBranchTarget local = new(@"C:\src\my app", "main", LocalHeadKind.WorkingTree);

        Assert.Equal(["src/Generated/**"], store.Resolve(local.SyntheticKey.Repository).MechanicalPaths);
    }

    [Fact]
    public async Task ResettingEverythingRemovesTheRepositoryFile()
    {
        ReviewEngine.ReviewEngineClient client = await StartAsync();
        ReviewRules own = new();
        own.SkippedPaths.Add("src/Legacy/");
        await client.UpdateReviewSettingsAsync(new UpdateReviewSettingsRequest { Owner = "northwind", Name = "orders-api", Rules = own });

        ReviewSettingsReply reply = await client.UpdateReviewSettingsAsync(new UpdateReviewSettingsRequest { Owner = "northwind", Name = "orders-api", Rules = new ReviewRules() });

        Assert.False(File.Exists(reply.RepositorySettingsPath));
    }

    [Theory]
    [InlineData("..", "orders-api")]
    [InlineData("northwind", "a/b")]
    [InlineData("northwind", "")]
    public async Task RepositoryNamesThatCouldEscapeTheDataFolderAreRejected(string owner, string name)
    {
        ReviewEngine.ReviewEngineClient client = await StartAsync();
        ReviewRules rules = new();
        rules.SkippedPaths.Add("x/");

        RpcException ex = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.UpdateReviewSettingsAsync(new UpdateReviewSettingsRequest { Owner = owner, Name = name, Rules = rules }));

        Assert.Equal(StatusCode.InvalidArgument, ex.StatusCode);
    }

    [Fact]
    public async Task RemovedAiSettingsAreDroppedFromSettingsJsonOnStart()
    {
        Directory.CreateDirectory(_engine.DataDirectory);
        await File.WriteAllTextAsync(EngineSettings.PathIn(_engine.DataDirectory), """
            {
              "privacy": { "allowCodeToAgents": true, "allowCodeToFastModel": true },
              "jev": { "enabled": true, "model": "typesafe/jev-1.13" },
              "agents": { "enabled": true },
              "fastModel": { "model": "@cf/zai-org/glm-5.3-flash" },
              "inbox": { "watchedRepositories": ["acme/shop"] },
              "review": { "sensitivity": { "minimumPeers": 5 }, "ignoredNames": ["IClock"], "mechanicalPaths": ["src/Generated/**"] }
            }
            """);

        await StartAsync(keepSettings: true);
        _ = _engine.Services.GetRequiredService<EngineSettings>();

        string json = await File.ReadAllTextAsync(EngineSettings.PathIn(_engine.DataDirectory));
        Assert.False(EngineSettings.HasUnknownKeys(json));
        Assert.DoesNotContain("jev", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sensitivity", json, StringComparison.OrdinalIgnoreCase);
        EngineSettings saved = EngineSettings.Load(_engine.DataDirectory);
        Assert.Equal(["acme/shop"], saved.Inbox.WatchedRepositories);
        Assert.Equal(["src/Generated/**"], saved.Review.MechanicalPaths);
    }

    [Fact]
    public void SavingTheEngineSectionsKeepsTheAppKeys()
    {
        Directory.CreateDirectory(_engine.DataDirectory);
        File.WriteAllText(EngineSettings.PathIn(_engine.DataDirectory), """{ "Theme": "Dark", "InspectorWidth": 420, "inbox": { "pollSeconds": 30 } }""");

        EngineSettings settings = EngineSettings.Load(_engine.DataDirectory);
        (settings with { Inbox = settings.Inbox with { WatchedRepositories = ["acme/shop"] } }).Save(_engine.DataDirectory);

        string json = File.ReadAllText(EngineSettings.PathIn(_engine.DataDirectory));
        Assert.Contains("\"Theme\": \"Dark\"", json, StringComparison.Ordinal);
        Assert.Contains("\"InspectorWidth\": 420", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"inbox\"", json, StringComparison.Ordinal);
        Assert.False(EngineSettings.HasUnknownKeys(json));
        EngineSettings saved = EngineSettings.Load(_engine.DataDirectory);
        Assert.Equal(["acme/shop"], saved.Inbox.WatchedRepositories);
        Assert.Equal(30, saved.Inbox.PollSeconds);
    }

    [Fact]
    public void KnownSettingsAreLeftAlone()
    {
        Assert.False(EngineSettings.HasUnknownKeys("""{ "inbox": { "pollSeconds": 60 }, "review": { "skippedPaths": [] } }"""));
        Assert.False(EngineSettings.HasUnknownKeys("""{ "Theme": "Dark", "Inbox": { "PollSeconds": 60 } }"""));
        Assert.True(EngineSettings.HasUnknownKeys("""{ "privacy": {} }"""));
        Assert.True(EngineSettings.HasUnknownKeys("""{ "review": { "ignoredNames": [] } }"""));
    }

    [Fact]
    public async Task CredentialsForRemovedServicesAreDeletedOnStart()
    {
        _secrets.Write("Lumen/OpenRouter", "sk-or-test");
        _secrets.Write("Lumen/Cloudflare/ApiToken", "cf-test");
        _secrets.Write("SomethingElse", "keep");

        await StartAsync();

        Assert.Null(_secrets.Read("Lumen/OpenRouter"));
        Assert.Null(_secrets.Read("Lumen/Cloudflare/ApiToken"));
        Assert.Equal("keep", _secrets.Read("SomethingElse"));
    }

    private sealed class MemorySecretStore : ISecretStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        public bool IsAvailable => true;

        public string? Read(string name) => _values.GetValueOrDefault(name);

        public void Write(string name, string secret) => _values[name] = secret;

        public bool Delete(string name) => _values.Remove(name);
    }
}
