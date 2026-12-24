namespace Lumen.Engine.Symbols;

/// <summary>
/// One build of a side's workspace, as the code that builds it sees it. A build let go may still run, for a query that
/// waits for it, but once another has replaced it, only that one speaks for the side.
/// </summary>
public sealed class WorkspaceBuild(Action<Action> unlessReplaced, CancellationToken stop)
{
    /// <summary>Cancelled when nobody wants the workspace any more.</summary>
    public CancellationToken Stop { get; } = stop;

    /// <summary>Says something about the side, such as how far it is, unless another build has taken this one's place.</summary>
    public void UnlessReplaced(Action action) => unlessReplaced(action);
}
