using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Lumen.Code.Symbols;

/// <summary>
/// The documentation file beside an assembly, read when a hover first asks for it. The framework's hold tens of
/// megabytes of comments, so they are held weakly: a hover soon after finds them, and memory running short doesn't.
/// </summary>
internal sealed class DocumentationOnDisk(string path) : DocumentationProvider
{
    private readonly WeakReference<Comments> _comments = new(new Comments(path));

    protected override string? GetDocumentationForSymbol(string documentationMemberID, CultureInfo preferredCulture, CancellationToken cancellationToken = default)
    {
        if (!_comments.TryGetTarget(out Comments? comments))
        {
            comments = new Comments(path);
            _comments.SetTarget(comments);
        }

        return comments.Of(documentationMemberID, preferredCulture, cancellationToken);
    }

    public override bool Equals(object? obj) => obj is DocumentationOnDisk other && other.Path == Path;

    public override int GetHashCode() => Path.GetHashCode(StringComparison.Ordinal);

    private string Path => path;

    /// <summary>Roslyn's reader of these files; it reads the whole file once and keeps every comment.</summary>
    private sealed class Comments(string path) : XmlDocumentationProvider
    {
        public string? Of(string member, CultureInfo culture, CancellationToken cancellationToken) => GetDocumentationForSymbol(member, culture, cancellationToken);

        protected override Stream GetSourceStream(CancellationToken cancellationToken) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        public override bool Equals(object? obj) => ReferenceEquals(this, obj);

        public override int GetHashCode() => path.GetHashCode(StringComparison.Ordinal);
    }
}
