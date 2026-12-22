using System.Diagnostics;
using System.Text;

namespace Lumen.Repository;

/// <summary>
/// Reads many files of one commit through a single <c>git cat-file --batch</c> process instead of one process per file
/// (the code workspace reads every C#, project and view file of a side). Read-only: it only asks the object database.
/// </summary>
internal static class GitObjectReader
{
    /// <summary>A file larger than this (64 MB) is left out rather than held in memory: nothing reviewed is that big.</summary>
    public const long MaxBlobBytes = 64L * 1024 * 1024;

    /// <summary>
    /// The text of each path at <paramref name="commit"/>; paths that are missing or aren't files are left out. Text is
    /// decoded as <see cref="File.ReadAllText(string)"/> decodes a file (UTF-8 unless a byte order mark says otherwise, and
    /// no byte order mark in the text). With <paramref name="absent"/>, every path git reports missing is added to it: not
    /// in the commit, or (under <c>GIT_NO_LAZY_FETCH</c>) contents the clone doesn't have yet.
    /// </summary>
    public static Task<IReadOnlyDictionary<string, string>> ReadAsync(
        string workingDirectory,
        string commit,
        IReadOnlyList<string> paths,
        Func<string, string> relative,
        IReadOnlyDictionary<string, string>? environment,
        CancellationToken cancellationToken,
        ICollection<string>? absent = null) =>
        ReadAsync(workingDirectory, commit, paths, relative, environment, Text, cancellationToken, absent);

    /// <summary>The same, with each file's bytes turned into whatever <paramref name="decode"/> makes of them (the bytes themselves for an assembly).</summary>
    public static async Task<IReadOnlyDictionary<string, T>> ReadAsync<T>(
        string workingDirectory,
        string commit,
        IReadOnlyList<string> paths,
        Func<string, string> relative,
        IReadOnlyDictionary<string, string>? environment,
        Func<byte[], T> decode,
        CancellationToken cancellationToken,
        ICollection<string>? absent = null)
    {
        Dictionary<string, T> files = new(StringComparer.Ordinal);
        await ReadBlobsAsync(workingDirectory, commit, paths, relative, environment, (path, bytes) => files[path] = decode(bytes), absent, cancellationToken)
            .ConfigureAwait(false);
        return files;
    }

    public static string Text(byte[] bytes)
    {
        using StreamReader reader = new(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static async Task ReadBlobsAsync(
        string workingDirectory,
        string commit,
        IReadOnlyList<string> paths,
        Func<string, string> relative,
        IReadOnlyDictionary<string, string>? environment,
        Action<string, byte[]> blob,
        ICollection<string>? absent,
        CancellationToken cancellationToken)
    {
        // A path that can't be named is simply not read: absolute, "..", or holding a line break (git allows one in a file
        // name, but a request here is one line, so it would be read as two and every later answer would be off by one).
        List<(string Path, string Spec)> wanted = new(paths.Count);
        foreach (string path in paths)
        {
            try
            {
                string name = relative(path);
                if (!name.Contains('\n', StringComparison.Ordinal))
                {
                    wanted.Add((path, $"{commit}:{name}"));
                }
            }
            catch (ArgumentException)
            {
                // A path that is not a valid git object name has no content to read.
            }
        }

        if (wanted.Count == 0)
        {
            return;
        }

        ProcessStartInfo start = new("git")
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,

            // Paths go in as bytes git compares; the console's code page would lose accents and other scripts.
            StandardInputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in new[] { "-c", "core.quotepath=false", "cat-file", "--batch" })
        {
            start.ArgumentList.Add(arg);
        }

        if (environment is not null)
        {
            foreach ((string key, string value) in environment)
            {
                start.Environment[key] = value;
            }
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("git could not be started.");
        using CancellationTokenRegistration registration = cancellationToken.Register(() =>
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // The process already exited.
            }
        });

        Task<string> stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        Task writer = Task.Run(
            async () =>
            {
                try
                {
                    foreach ((string _, string spec) in wanted)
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

        await using BufferedStream output = new(process.StandardOutput.BaseStream, 1 << 16);
        foreach ((string path, string _) in wanted)
        {
            string? header = await ReadLineAsync(output, cancellationToken).ConfigureAwait(false);
            if (header is null)
            {
                break;
            }

            // "<sha> <type> <size>", or "<spec> missing" with no content after it: the path isn't in the commit, or (under
            // GIT_NO_LAZY_FETCH) the clone doesn't have its contents yet. The caller tells the two apart if it needs to.
            string[] parts = header.Split(' ');
            if (parts.Length < 3 || !long.TryParse(parts[^1], out long size) || size < 0)
            {
                if (header.EndsWith(" missing", StringComparison.Ordinal))
                {
                    absent?.Add(path);
                }

                continue;
            }

            if (parts[^2] != "blob" || size > MaxBlobBytes)
            {
                await SkipAsync(output, size + 1, cancellationToken).ConfigureAwait(false);
                continue;
            }

            byte[] buffer = new byte[size];
            int read = 0;
            while (read < size)
            {
                int n = await output.ReadAsync(buffer.AsMemory(read), cancellationToken).ConfigureAwait(false);
                if (n == 0)
                {
                    break;
                }

                read += n;
            }

            output.ReadByte(); // the newline after the content
            if (read == size)
            {
                blob(path, buffer);
            }
        }

        await writer.ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        await stderr.ConfigureAwait(false);
    }

    /// <summary>Reads past content that isn't kept (and the newline after it) without holding it.</summary>
    private static async Task SkipAsync(Stream stream, long count, CancellationToken ct)
    {
        byte[] scratch = new byte[1 << 16];
        while (count > 0)
        {
            int n = await stream.ReadAsync(scratch.AsMemory(0, (int)Math.Min(scratch.Length, count)), ct).ConfigureAwait(false);
            if (n == 0)
            {
                return;
            }

            count -= n;
        }
    }

    private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken ct)
    {
        List<byte> bytes = new(96);
        byte[] one = new byte[1];
        while (true)
        {
            int n = await stream.ReadAsync(one, ct).ConfigureAwait(false);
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
