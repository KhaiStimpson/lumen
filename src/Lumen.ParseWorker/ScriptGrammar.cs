namespace Lumen.ParseWorker;

/// <summary>The grammars the worker holds; sent as a number.</summary>
internal enum ScriptGrammar
{
    TypeScript,
    Tsx,

    /// <summary>JavaScript with JSX. Not read as TSX: <c>a &lt; b > (c)</c> compares here and calls there.</summary>
    JavaScript,
}
