using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Lumen.Roslyn.Slicing;

/// <summary>
/// One preorder walk of a file's syntax tree (the order <c>DescendantNodes</c> gives), with each node's subtree as a
/// range of the walk and the nodes the reader asks about listed by kind. "Every X under this node" is then a slice of a
/// list instead of another walk of the subtree, and the answers come out in the same order.
/// </summary>
internal sealed class SyntaxWalk
{
    private readonly Dictionary<SyntaxNode, (int Start, int End)> _ranges = new(ReferenceEqualityComparer.Instance);
    private int _next;

    public SyntaxWalk(SyntaxNode root)
    {
        // An explicit stack: a long chain of `+` or calls nests deeper than recursion safely goes.
        Stack<(SyntaxNode Node, int Start, ChildSyntaxList.Enumerator Children)> stack = new();
        stack.Push((root, Visit(root), root.ChildNodesAndTokens().GetEnumerator()));
        while (stack.Count > 0)
        {
            (SyntaxNode node, int start, ChildSyntaxList.Enumerator children) = stack.Pop();
            bool descended = false;
            while (children.MoveNext())
            {
                if (children.Current.AsNode() is { } child)
                {
                    stack.Push((node, start, children));
                    stack.Push((child, Visit(child), child.ChildNodesAndTokens().GetEnumerator()));
                    descended = true;
                    break;
                }
            }

            // Only members (types, methods, top-level statements…) are ever asked for their subtree.
            if (!descended && node is MemberDeclarationSyntax)
            {
                _ranges[node] = (start, _next);
            }
        }
    }

    public List<NamespaceDeclarationSyntax> Namespaces { get; } = [];

    public List<UsingDirectiveSyntax> Usings { get; } = [];

    public List<BaseTypeDeclarationSyntax> Types { get; } = [];

    public List<DelegateDeclarationSyntax> Delegates { get; } = [];

    public List<InvocationExpressionSyntax> Invocations { get; } = [];

    public List<BaseObjectCreationExpressionSyntax> Creations { get; } = [];

    public Ranked<SimpleNameSyntax> SimpleNames { get; } = new();

    public Ranked<ObjectCreationExpressionSyntax> ObjectCreations { get; } = new();

    public Ranked<ImplicitObjectCreationExpressionSyntax> ImplicitCreations { get; } = new();

    public Ranked<MemberAccessExpressionSyntax> MemberAccesses { get; } = new();

    /// <summary>Nodes that declare a name for something that is not a type (see <see cref="CSharpReader"/>'s Declared).</summary>
    public Ranked<SyntaxNode> Declarations { get; } = new();

    /// <summary>The nodes of <paramref name="list"/> under <paramref name="scope"/>, not counting the scope itself, in walk order.</summary>
    public IEnumerable<T> Within<T>(SyntaxNode scope, Ranked<T> list)
        where T : SyntaxNode
    {
        (int start, int end) = _ranges[scope];
        for (int i = list.FirstAtOrAfter(start + 1); i < list.Count && list.Rank(i) < end; i++)
        {
            yield return list[i];
        }
    }

    private int Visit(SyntaxNode node)
    {
        int rank = _next++;
        switch (node)
        {
            case NamespaceDeclarationSyntax ns:
                Namespaces.Add(ns);
                break;
            case UsingDirectiveSyntax u:
                Usings.Add(u);
                break;
            case BaseTypeDeclarationSyntax t:
                Types.Add(t);
                break;
            case DelegateDeclarationSyntax d:
                Delegates.Add(d);
                break;
            case InvocationExpressionSyntax call:
                Invocations.Add(call);
                break;
            case SimpleNameSyntax name:
                SimpleNames.Add(rank, name);
                break;
            case MemberAccessExpressionSyntax access:
                MemberAccesses.Add(rank, access);
                break;
        }

        if (node is BaseObjectCreationExpressionSyntax created)
        {
            Creations.Add(created);
            if (created is ObjectCreationExpressionSyntax explicitNew)
            {
                ObjectCreations.Add(rank, explicitNew);
            }
            else if (created is ImplicitObjectCreationExpressionSyntax implicitNew)
            {
                ImplicitCreations.Add(rank, implicitNew);
            }
        }

        if (CSharpReader.DeclaredIdentifier(node).ValueText.Length > 0)
        {
            Declarations.Add(rank, node);
        }

        return rank;
    }

    /// <summary>Nodes of one kind with their place in the walk, in walk order.</summary>
    internal sealed class Ranked<T>
        where T : SyntaxNode
    {
        private readonly List<int> _ranks = [];
        private readonly List<T> _nodes = [];

        public int Count => _nodes.Count;

        public T this[int index] => _nodes[index];

        public int Rank(int index) => _ranks[index];

        public void Add(int rank, T node)
        {
            _ranks.Add(rank);
            _nodes.Add(node);
        }

        public int FirstAtOrAfter(int rank)
        {
            int found = _ranks.BinarySearch(rank);
            return found >= 0 ? found : ~found;
        }
    }
}
