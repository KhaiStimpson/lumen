using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Lumen.Code.Symbols;

/// <summary>Gives Roslyn a file's text when it first reads the file. Projects that compile the same file share one loader.</summary>
internal sealed class PackedTextLoader(PackedText packed, string path) : TextLoader
{
    private readonly VersionStamp _version = VersionStamp.Create();
    private readonly Lock _gate = new();
    private SourceText? _text;

    public override Task<TextAndVersion> LoadTextAndVersionAsync(LoadTextOptions options, CancellationToken cancellationToken) =>
        Task.FromResult(TextAndVersion.Create(Text(options.ChecksumAlgorithm), _version, path));

    private SourceText Text(SourceHashAlgorithm checksumAlgorithm)
    {
        lock (_gate)
        {
            if (_text is null || _text.ChecksumAlgorithm != checksumAlgorithm)
            {
                string text = packed.ToString();
                string readable = CSharpSource.Readable(text);
                _text = ReferenceEquals(readable, text)
                    ? new PackedSourceText(packed, text, checksumAlgorithm)
                    : SourceText.From(readable, Encoding.UTF8, checksumAlgorithm);
            }

            return _text;
        }
    }
}
