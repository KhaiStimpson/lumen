using System.Runtime.InteropServices;

namespace Lumen.ParseWorker;

/// <summary>
/// Parses scripts for the engine, one at a time, until its input closes. It exists to be killed: tree-sitter is native
/// code that some files make run for minutes, take gigabytes or abort, and nothing inside its process can stop that. The
/// engine starts it with a memory limit, ends it when a file takes too long, and starts another.
/// </summary>
/// <remarks>
/// First it writes every grammar's kind and field names. Then, for each request (grammar, length, UTF-16 text), whether
/// the file was read and, if so, whether it has errors, the node count and the nodes.
/// </remarks>
internal static class Program
{
    private static void Main()
    {
        using BinaryReader input = new(new BufferedStream(Console.OpenStandardInput()));
        using BinaryWriter output = new(new BufferedStream(Console.OpenStandardOutput()));

        // In the order of ScriptGrammar.
        ScriptParser[] parsers =
        [
            new(TreeSitterNative.TypeScriptLanguage()),
            new(TreeSitterNative.TsxLanguage()),
            new(TreeSitterNative.JavaScriptLanguage()),
        ];
        foreach (ScriptParser parser in parsers)
        {
            WriteNames(output, parser.Kinds);
            WriteNames(output, parser.Fields);
        }

        output.Flush();
        try
        {
            while (true)
            {
                int grammar = input.ReadInt32();
                char[] text = new char[input.ReadInt32()];
                input.BaseStream.ReadExactly(MemoryMarshal.AsBytes(text.AsSpan()));

                List<WireNode>? nodes = parsers[grammar].Parse(text, out bool hasErrors);
                output.Write(nodes is not null);
                if (nodes is not null)
                {
                    output.Write(hasErrors);
                    output.Write(nodes.Count);
                    output.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(nodes)));
                }

                output.Flush();
            }
        }
        catch (EndOfStreamException)
        {
            // The engine closed the pipe or is gone.
        }
    }

    private static void WriteNames(BinaryWriter output, string[] names)
    {
        output.Write(names.Length);
        foreach (string name in names)
        {
            output.Write(name);
        }
    }
}
