using Lumen.Analysis;
using Lumen.Domain;

namespace Lumen.Engine.Tests;

public sealed class EngineSettingsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"lumen-settings-{Guid.NewGuid():N}");

    private EngineSettings Load(string json)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(EngineSettings.PathIn(_directory), json);
        return EngineSettings.Load(_directory);
    }

    [Fact]
    public void NullSettingsSectionsUseSafeDefaults()
    {
        EngineSettings settings = Load("""{"inbox":null,"review":null}""");

        Assert.NotNull(settings.Inbox);
        Assert.NotNull(settings.Review);
    }

    [Fact]
    public void NullReviewValuesCannotBreakTheSettingsPanelOrAnalysis()
    {
        EngineSettings settings = Load("""
            {"review":{"mechanicalPaths":[null," src/Gen/** ","src/Gen/**"],"skippedPaths":null}}
            """);

        Assert.Equal(["src/Gen/**"], settings.Review.MechanicalPaths);
        Assert.Empty(settings.Review.SkippedPaths);
    }

    [Fact]
    public void SavedInboxViewsSurviveASaveAndHandEditedNullsAndDuplicatesAreDropped()
    {
        EngineSettings settings = Load("""
            {"inbox":{"watchedRepositories":["acme/shop"],"savedViews":[null,{"name":" Mine red ","query":"is:mine checks:failing"},{"name":"mine red","query":"x"},{"name":"","query":"y"},{"name":"No query"}]}}
            """);

        Assert.Equal([new SavedInboxViewPreference("Mine red", "is:mine checks:failing"), new SavedInboxViewPreference("No query", "")], settings.Inbox.SavedViews);
        settings.Save(_directory);
        Assert.Equal(settings.Inbox.SavedViews, EngineSettings.Load(_directory).Inbox.SavedViews);
    }

    [Fact]
    public void InvalidJsonKeepsTheSafeFallback()
    {
        EngineSettings settings = Load("{");

        Assert.Empty(settings.Review.MechanicalPaths);
        Assert.Empty(settings.Inbox.WatchedRepositories);
    }

    [Fact]
    public void RemovedSectionsAreIgnoredOnLoad()
    {
        EngineSettings settings = Load("""{"privacy":{"allowCodeToAgents":true},"jev":{"enabled":true},"review":{"skippedPaths":["x/"]}}""");

        Assert.Equal(["x/"], settings.Review.SkippedPaths);
    }

    [Fact]
    public void NullEntriesInRepositoryOverridesAreIgnored()
    {
        EngineSettingsStore engine = new EngineSettingsStore(new EngineSettings(), _directory);
        ReviewSettingsStore store = new ReviewSettingsStore(engine, _directory);
        RepositoryRef repository = new RepositoryRef("acme", "billing");
        string path = store.PathFor(repository);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{"mechanicalPaths":[null," src/Gen/** "],"skippedPaths":null}""");

        ReviewSettings resolved = store.Resolve(repository);

        Assert.Equal(["src/Gen/**"], resolved.MechanicalPaths);
        Assert.Empty(resolved.SkippedPaths);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
