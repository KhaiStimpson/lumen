using System.Diagnostics;
using System.Runtime.InteropServices;
using Lumen.ParseWorker;

namespace Lumen.Code.TypeScript;

/// <summary>
/// The engine's end of one <c>Lumen.ParseWorker</c> process. What it answers is checked, not trusted: it ran native code
/// on a pull request's text.
/// </summary>
internal sealed class ParseWorkerProcess : IDisposable
{
    public const long MaxBytes = 512L * 1024 * 1024;

    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(30);

    // What .NET needs to start. Nothing else of the engine's environment goes along: it can hold a GitHub token.
    private static readonly string[] KeptVariables = ["SystemRoot", "DOTNET_ROOT", "DOTNET_ROOT_X64"];

    private readonly Process _process;
    private readonly WorkerJob _job;
    private readonly BinaryReader _output;
    private readonly BinaryWriter _input;
    private readonly string[][] _kinds;
    private readonly string[][] _fields;

    /// <summary>Starts a worker and waits until it can parse. Fails with an <see cref="IOException"/> when it doesn't get there.</summary>
    public ParseWorkerProcess(CancellationToken cancellationToken)
    {
        ProcessStartInfo start = new(Path.Combine(AppContext.BaseDirectory, "Lumen.ParseWorker.exe"))
        {
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment.Clear();
        foreach (string name in KeptVariables)
        {
            if (Environment.GetEnvironmentVariable(name) is { } value)
            {
                start.Environment[name] = value;
            }
        }

        start.Environment["DOTNET_EnableDiagnostics"] = "0";
        _process = Process.Start(start) ?? throw new InvalidOperationException("The parse worker did not start.");
        try
        {
            // It reads nothing from a pull request until the limits are on.
            _job = new WorkerJob(_process, MaxBytes);
        }
        catch
        {
            _process.Kill();
            _process.Dispose();
            throw;
        }

        // tree-sitter says why it aborts; read so that the pipe can't fill, and dropped.
        _process.BeginErrorReadLine();
        _output = new BinaryReader(new BufferedStream(_process.StandardOutput.BaseStream));
        _input = new BinaryWriter(_process.StandardInput.BaseStream);
        try
        {
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stop.CancelAfter(StartLimit);
            using CancellationTokenRegistration kill = stop.Token.Register(Kill);
            int grammars = Enum.GetValues<ScriptGrammar>().Length;
            _kinds = new string[grammars][];
            _fields = new string[grammars][];
            for (int i = 0; i < grammars; i++)
            {
                _kinds[i] = ReadNames();
                _fields[i] = ReadNames();
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>False once it was killed or died: it can't be asked again.</summary>
    public bool IsUsable { get; private set; } = true;

    /// <summary>Whether the process is gone, asked for or not.</summary>
    public bool HasExited => _process.HasExited;

    /// <summary>
    /// The file's tree, or null when the worker refused it, ran out of memory, crashed or was killed because
    /// <paramref name="stop"/> was cancelled.
    /// </summary>
    public TypeScriptTree? Parse(ScriptGrammar grammar, string text, CancellationToken stop)
    {
        IsUsable = false;
        TypeScriptTree? tree;
        using (stop.Register(Kill))
        {
            try
            {
                _input.Write((int)grammar);
                _input.Write(text.Length);
                _input.Write(MemoryMarshal.AsBytes(text.AsSpan()));
                _input.Flush();
                tree = _output.ReadBoolean() ? ReadTree(grammar, text) : null;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                return null;
            }
        }

        // The registration is gone, so a kill either happened by now or never will.
        IsUsable = !stop.IsCancellationRequested;
        return IsUsable ? tree : null;
    }

    public void Dispose()
    {
        IsUsable = false;
        Kill();
        _output.Dispose();
        try
        {
            _input.Dispose();
        }
        catch (IOException)
        {
            // It writes out what it still holds, and the worker is gone.
        }

        _job.Dispose();
        _process.Dispose();
    }

    private TypeScriptTree ReadTree(ScriptGrammar grammar, string text)
    {
        bool hasErrors = _output.ReadBoolean();
        int count = _output.ReadInt32();
        if (count is < 1 or > ParseLimits.MaxNodes)
        {
            throw new InvalidDataException();
        }

        WireNode[] wire = new WireNode[count];
        _output.BaseStream.ReadExactly(MemoryMarshal.AsBytes(wire.AsSpan()));
        return TypeScriptTree.FromWire(text, wire, _kinds[(int)grammar], _fields[(int)grammar], hasErrors);
    }

    private string[] ReadNames()
    {
        string[] names = new string[_output.ReadInt32()];
        for (int i = 0; i < names.Length; i++)
        {
            names[i] = _output.ReadString();
        }

        return names;
    }

    /// <summary>Ends the process; whoever is reading its answer gets the end of the stream.</summary>
    internal void Kill()
    {
        try
        {
            _process.Kill();
        }
        catch (InvalidOperationException)
        {
            // It has already ended.
        }
    }
}
