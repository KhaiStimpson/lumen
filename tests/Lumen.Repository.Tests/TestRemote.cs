using System.Text;
using Lumen.Domain;

namespace Lumen.Repository.Tests;

/// <summary>
/// A throwaway local "GitHub" repository: main has base commits, a feature branch holds the PR,
/// and only refs/pull/7/head (as for a fork PR) points at the feature tip, so a clone does not see it.
/// </summary>
internal sealed class TestRemote : IDisposable
{
    public const int PullNumber = 7;
    public const int BigFileLines = 20_000;

    private static readonly GitRunner Git = new();

    private TestRemote(string root)
    {
        Root = root;
        RepoPath = Path.Combine(root, "remote");
        CacheRoot = Path.Combine(root, "cache");
    }

    public string Root { get; }

    public string RepoPath { get; }

    public string CacheRoot { get; }

    public string Url => new Uri(RepoPath).AbsoluteUri;

    public string ForkPointSha { get; private set; } = string.Empty;

    public string BaseSha { get; private set; } = string.Empty;

    public string HeadSha { get; private set; } = string.Empty;

    public static PullRequestKey Key { get; } = new(new RepositoryRef("octo", "widgets"), PullNumber);

    public static string BigFileBase { get; } = BuildBigFile(changed: false);

    public static string BigFileHead { get; } = BuildBigFile(changed: true);

    /// <summary>Built once per test run; each test gets its own copy of the folder, which is far cheaper than git.</summary>
    private static readonly Lazy<Task<TestRemote>> Template = new(
        async () =>
        {
            TestRemote template = new TestRemote(NewRoot());
            Directory.CreateDirectory(template.RepoPath);
            await template.InitializeAsync();
            AppDomain.CurrentDomain.ProcessExit += (_, _) => template.Dispose();
            return template;
        },
        LazyThreadSafetyMode.ExecutionAndPublication);

    public static async Task<TestRemote> CreateAsync()
    {
        TestRemote template = await Template.Value;
        TestRemote remote = new TestRemote(NewRoot())
        {
            ForkPointSha = template.ForkPointSha,
            BaseSha = template.BaseSha,
            HeadSha = template.HeadSha,
        };
        CopyDirectory(template.RepoPath, remote.RepoPath);
        return remote;
    }

    private static string NewRoot() => Path.Combine(Path.GetTempPath(), "lumen-repo-tests", Guid.NewGuid().ToString("N")[..12]);

    private static void CopyDirectory(string from, string to)
    {
        foreach (string dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        }

        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    public RepositoryWorkspaceOptions Options(Func<CancellationToken, Task<string?>>? tokenProvider = null) => new()
    {
        CacheRoot = CacheRoot,
        RemoteUrl = _ => Url,
        TokenProvider = tokenProvider,
    };

    public Task<string> AddFeatureCommitAsync(string file, string content) =>
        AddFeatureCommitAsync(file, System.Text.Encoding.UTF8.GetBytes(content));

    public async Task<string> AddFeatureCommitAsync(string file, byte[] content)
    {
        await RunAsync("checkout", "-q", "--detach", $"refs/pull/{PullNumber}/head");
        string path = Path.Combine(RepoPath, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, content);
        await RunAsync("add", "-A");
        await RunAsync("commit", "-q", "-m", "more feature");
        HeadSha = await RevParseAsync("HEAD");
        await RunAsync("update-ref", $"refs/pull/{PullNumber}/head", HeadSha);
        await RunAsync("checkout", "-q", "main");
        return HeadSha;
    }

    /// <summary>
    /// Adds a file to the pull request under a name that can't exist on disk here (a line break, say), holding the
    /// contents of <paramref name="copyOf"/>: built in a scratch index, so git never tries to write it. (Git for Windows
    /// refuses such a name by default; a repository made elsewhere can still hold one.)
    /// </summary>
    public async Task<string> AddFeatureEntryAsync(string path, string copyOf)
    {
        string pull = $"refs/pull/{PullNumber}/head";
        Dictionary<string, string> env = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = Path.Combine(Root, "scratch.index") };
        async Task<string> Run(params string[] args) =>
            (await TestRemote.Git.RunAsync(RepoPath, ["-c", "user.name=t", "-c", "user.email=t@t", "-c", "core.protectNTFS=false", .. args], CancellationToken.None, env)).StandardOutput.Trim();

        await Run("read-tree", pull);
        string blob = await Run("rev-parse", $"{pull}:{copyOf}");
        await Run("update-index", "--add", "--cacheinfo", $"100644,{blob},{path}");
        string tree = await Run("write-tree");
        HeadSha = await Run("commit-tree", tree, "-p", pull, "-m", "odd name");
        await Run("update-ref", pull, HeadSha);
        return HeadSha;
    }

    public Task<GitResult> RunAsync(params string[] args) =>
        Git.RunAsync(RepoPath, ["-c", "user.name=t", "-c", "user.email=t@t", "-c", "core.autocrlf=false", .. args], CancellationToken.None);

    public static Task<GitResult> RunInAsync(string directory, params string[] args) =>
        Git.RunAsync(directory, args, CancellationToken.None);

    public void Dispose() => GitRepositoryWorkspace.DeleteDirectory(Root);

    private async Task InitializeAsync()
    {
        await RunAsync("init", "-q", "-b", "main");
        await RunAsync("config", "uploadpack.allowFilter", "true");

        await WriteAsync("README.md", "# Widgets\n");
        await WriteAsync("src/Widget.cs", "class Widget\n{\n    int Size => 1;\n}\n");
        await WriteAsync("src/Old.cs", "class Old { }\n");
        await WriteAsync("data/big.txt", BigFileBase);
        await RunAsync("add", "-A");
        await RunAsync("commit", "-q", "-m", "base");
        ForkPointSha = await RevParseAsync("HEAD");

        await RunAsync("checkout", "-q", "-b", "feature");
        await WriteAsync("src/Widget.cs", "class Widget\n{\n    int Size => 2;\n}\n");
        await WriteAsync("src/Added.cs", "class Added { }\n");
        await WriteAsync("data/big.txt", BigFileHead);
        await RunAsync("rm", "-q", "src/Old.cs");
        await RunAsync("add", "-A");
        await RunAsync("commit", "-q", "-m", "feature");
        HeadSha = await RevParseAsync("HEAD");
        await RunAsync("update-ref", $"refs/pull/{PullNumber}/head", HeadSha);

        await RunAsync("checkout", "-q", "main");
        await RunAsync("branch", "-q", "-D", "feature");
        await WriteAsync("README.md", "# Widgets\n\nMain moved on.\n");
        await RunAsync("commit", "-q", "-am", "main moves");
        BaseSha = await RevParseAsync("HEAD");
    }

    private async Task WriteAsync(string relative, string content)
    {
        string path = Path.Combine(RepoPath, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content);
    }

    private async Task<string> RevParseAsync(string rev) =>
        (await Git.RunAsync(RepoPath, ["rev-parse", rev], CancellationToken.None)).StandardOutput.Trim();

    private static string BuildBigFile(bool changed)
    {
        StringBuilder builder = new StringBuilder();
        for (int i = 1; i <= BigFileLines; i++)
        {
            bool modified = changed && i % 1000 == 0;
            builder.Append(modified ? $"line {i} changed\n" : $"line {i}\n");
        }

        return builder.ToString();
    }
}
