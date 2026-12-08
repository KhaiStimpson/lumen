using System.Diagnostics;
using System.Text;

namespace Lumen.Repository;

/// <summary>
/// Reads many files of one commit through a single <c>git cat-file --batch</c> process instead of one process per file
/// (the code workspace reads every C#, project and view file of a side). Read-only: it only asks the object database.
/// </summary>
internal static class GitObjectReader
{
    /// <summary>
    /// The text of each path at <paramref name="commit"/>; paths that are missing or aren't files are left out. Text is
    /// decoded as <see cref="File.ReadAllText(string)"/> decodes a file (UTF-8 unless a byte order mark says otherwise, and
    /// no byte order mark in the text), so a file reads the same from git as from a working tree. With
    /// <paramref name="absent"/>, every path git reports missing is added to it: not in the commit, or (under
    /// <c>GIT_NO_LAZY_FETCH</c>) contents the clone doesn't have yet.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, string>> ReadAsync(
        string workingDirectory,
        string commit,
        IReadOnlyList<string> paths,
        Func<string, string> relative,
        IReadOnlyDictionary<string, string>? environment,
        CancellationToken cancellationToken,
        ICollection<string>? absent = null)
    {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        if (paths.Count == 0)
        {
            return texts;
        }

        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in new[] { "-c", "core.quotepath=false", "cat-file", "--batch" })
        {
            start.ArgumentList.Add(arg);
        }

        if (environment is not null)
        {
            foreach (var (key, value) in environment)
            {
                start.Environment[key] = value;
            }
        }

        // A path that can't be named (absolute, "..") is simply not read.
        var wanted = new List<(string Path, string Spec)>(paths.Count);
        foreach (var path in paths)
        {
            try
            {
                wanted.Add((path, $"{commit}:{relative(path)}"));
            }
            catch (ArgumentException)
            {
            }
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("git could not be started.");
        using var registration = cancellationToken.Register(() =>
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
        });

        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var writer = Task.Run(
            async () =>
            {
                try
                {
                    foreach (var (_, spec) in wanted)
                    {
                        await process.StandardInput.WriteAsync((spec + "\n").AsMemory(), cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (IOException)
                {
                    // git went away; the reader sees the end of output.
                }
                finally
                {
                    process.StandardInput.Close();
                }
            },
            CancellationToken.None);

        var output = new BufferedStream(process.StandardOutput.BaseStream, 1 << 16);
        foreach (var (path, _) in wanted)
        {
            var header = await ReadLineAsync(output, cancellationToken).ConfigureAwait(false);
            if (header is null)
            {
                break;
            }

            // "<sha> <type> <size>", or "<spec> missing" with no content after it: the path isn't in the commit, or (under
            // GIT_NO_LAZY_FETCH) the clone doesn't have its contents yet. The caller tells the two apart if it needs to.
            var parts = header.Split(' ');
            if (parts.Length < 3 || !long.TryParse(parts[^1], out var size))
            {
                if (header.EndsWith(" missing", StringComparison.Ordinal))
                {
                    absent?.Add(path);
                }

                continue;
            }

            var buffer = new byte[size];
            var read = 0;
            while (read < size)
            {
                var n = await output.ReadAsync(buffer.AsMemory(read, (int)(size - read)), cancellationToken).ConfigureAwait(false);
                if (n == 0)
                {
                    break;
                }

                read += n;
            }

            output.ReadByte(); // the newline after the content
            if (parts[^2] == "blob")
            {
                using var reader = new StreamReader(new MemoryStream(buffer), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                texts[path] = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        await writer.ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        await stderr.ConfigureAwait(false);
        return texts;
    }

    private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken ct)
    {
        var bytes = new List<byte>(96);
        var one = new byte[1];
        while (true)
        {
            var n = await stream.ReadAsync(one, ct).ConfigureAwait(false);
            if (n == 0)
            {
                return bytes.Count == 0 ? null : Encoding.UTF8.GetString([.. bytes]);
            }

            if (one[0] == (byte)'\n')
            {
                return Encoding.UTF8.GetString([.. bytes]);
            }

            bytes.Add(one[0]);
        }
    }
}
