using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;

namespace Lumen.Code.Symbols;

/// <summary>
/// The Roslyn solution of a <see cref="CodeWorkspace"/> and what it has parsed and compiled so far. A symbol belongs to the
/// solution it was found in, so a query holds on to one of these from start to end, whatever the workspace lets go of.
/// </summary>
internal sealed class CodeSolution(IReadOnlyDictionary<string, List<DocumentId>> documents) : IDisposable
{
    private readonly ConcurrentDictionary<string, DocumentId> _generated = new(StringComparer.Ordinal);
    private readonly AdhocWorkspace _workspace = new();

    public Workspace Workspace => _workspace;

    public Solution Solution => _workspace.CurrentSolution;

    /// <summary>Something was parsed or compiled, and the solution holds on to it. One file's question can parse its whole project.</summary>
    public bool HasRead => Solution.Projects.Any(p => p.TryGetCompilation(out _) || p.Documents.Any(d => d.TryGetSyntaxTree(out _)));

    public void Add(SolutionInfo solution) => _workspace.AddSolution(solution);

    /// <summary>Adds documents that aren't the repository's own.</summary>
    public void AddGenerated(IReadOnlyList<DocumentInfo> generated)
    {
        Solution solution = _workspace.CurrentSolution;
        foreach (DocumentInfo document in generated)
        {
            solution = solution.AddDocument(document);
        }

        if (_workspace.TryApplyChanges(solution))
        {
            foreach (DocumentInfo document in generated)
            {
                _generated[document.FilePath!] = document.Id;
            }
        }
    }

    /// <summary>The document a path is read in: its own project's (the deepest project folder holding it) when it is in several.</summary>
    public Document? DocumentFor(string path) =>
        documents.TryGetValue(RepoPath.Normalize(path), out List<DocumentId>? ids) ? Solution.GetDocument(ids[0]) : null;

    /// <summary>A generated document (a view's projection) by its generated path.</summary>
    public Document? GeneratedDocument(string path) => _generated.TryGetValue(path, out DocumentId? id) ? Solution.GetDocument(id) : null;

    public void Dispose() => _workspace.Dispose();
}
