using System.Diagnostics;

namespace Lumen.TestSupport;

/// <summary>
/// Builds a throwaway git repository from the Razor Pages fixture (tests/fixtures/razor-pages-app): the base tree on
/// <c>main</c>, the head tree committed on <c>feature/ai-change</c>. Optionally leaves extra uncommitted edits in the
/// working tree for local-branch tests. Shells out to the git CLI; no network.
/// </summary>
public sealed class FixtureRepository : IDisposable
{
    private FixtureRepository(string root) => Root = root;

    public string Root { get; }

    public string BaseSha { get; private set; } = "";

    public string HeadSha { get; private set; } = "";

    public const string HeadBranch = "feature/ai-change";

    /// <summary>The fixture folder (base/, head/, answer-key.json), found from the test's output directory upwards.</summary>
    public static string FixtureDirectory
    {
        get
        {
            DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "tests", "fixtures", "razor-pages-app")))
            {
                dir = dir.Parent;
            }

            return dir is null
                ? throw new DirectoryNotFoundException("tests/fixtures/razor-pages-app not found above " + AppContext.BaseDirectory)
                : Path.Combine(dir.FullName, "tests", "fixtures", "razor-pages-app");
        }
    }

    /// <summary>Built once per test run; each test gets its own copy of the folder, which is far cheaper than git.</summary>
    private static readonly Lazy<FixtureRepository> Template = new(
        () =>
        {
            FixtureRepository template = Build(NewRoot());
            AppDomain.CurrentDomain.ProcessExit += (_, _) => template.Dispose();
            return template;
        },
        LazyThreadSafetyMode.ExecutionAndPublication);

    public static FixtureRepository Create(bool checkoutHead = true)
    {
        FixtureRepository template = Template.Value;
        FixtureRepository repo = new FixtureRepository(NewRoot()) { BaseSha = template.BaseSha, HeadSha = template.HeadSha };
        CopyTree(template.Root, repo.Root);
        if (!checkoutHead)
        {
            repo.Git("checkout", "-q", "main");
        }

        return repo;
    }

    private static string NewRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "lumen-fixture-repos", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(root);
        return root;
    }

    private static FixtureRepository Build(string root)
    {
        FixtureRepository repo = new FixtureRepository(root);
        repo.Git("init", "-q", "-b", "main");
        repo.Git("config", "core.autocrlf", "false");
        repo.Git("config", "user.name", "Fixture");
        repo.Git("config", "user.email", "fixture@example.invalid");
        CopyTree(Path.Combine(FixtureDirectory, "base"), root);
        repo.Git("add", "-A");
        repo.Git("commit", "-q", "-m", "Contoso Shop: base");
        repo.BaseSha = repo.Git("rev-parse", "HEAD").Trim();
        repo.Git("checkout", "-q", "-b", HeadBranch);
        ClearTree(root);
        CopyTree(Path.Combine(FixtureDirectory, "head"), root);
        repo.Git("add", "-A");
        repo.Git("commit", "-q", "-m", "AI change: invoices, notes, bulk edit, dashboard");
        repo.HeadSha = repo.Git("rev-parse", "HEAD").Trim();
        return repo;
    }

    public string Git(params string[] args)
    {
        ProcessStartInfo start = new ProcessStartInfo("git")
        {
            WorkingDirectory = Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        List<string> options = args.TakeWhile(a => a.StartsWith("--", StringComparison.Ordinal)).ToList();
        foreach (string option in options)
        {
            start.ArgumentList.Add(option);
        }

        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("core.autocrlf=false");
        foreach (string arg in args.Skip(options.Count))
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {error.Result}");
        }

        return output.Result;
    }

    public string PathOf(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    public void Write(string relative, string text)
    {
        string path = PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    public void Dispose()
    {
        try
        {
            foreach (string file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void CopyTree(string from, string to)
    {
        foreach (string dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        }

        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static void ClearTree(string root)
    {
        foreach (string dir in Directory.EnumerateDirectories(root).Where(d => Path.GetFileName(d) != ".git"))
        {
            Directory.Delete(dir, recursive: true);
        }

        foreach (string file in Directory.EnumerateFiles(root))
        {
            File.Delete(file);
        }
    }
}
