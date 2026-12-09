using Lumen.App.Diff.Symbols;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>Colours a C# display signature by its words: keywords, the symbol's own name, types and parameter names.</summary>
public static class SignatureColours
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "async", "bool", "byte", "char", "class", "const", "decimal", "delegate", "double", "enum", "event", "explicit",
        "extern", "false", "float", "implicit", "in", "int", "interface", "internal", "long", "namespace", "new", "null", "object",
        "operator", "out", "override", "params", "private", "protected", "public", "readonly", "record", "ref", "sbyte", "sealed",
        "short", "static", "string", "struct", "this", "true", "uint", "ulong", "ushort", "virtual", "void", "volatile", "dynamic",
        "var", "default", "required", "init", "get", "set", "scoped", "nint", "nuint", "unmanaged", "notnull", "where",
    };

    /// <summary>The engine's classified signature (Roslyn display parts), each run in its classification's colour.</summary>
    public static IReadOnlyList<SignatureRun> FromParts(IEnumerable<SignaturePart> parts) =>
        Merge([.. parts.Select(p => new SignatureRun(p.Text, p.Classification.Length == 0 ? SyntaxToken.Punctuation : SyntaxToken.For(p.Classification) ?? SyntaxToken.Text))]);

    /// <summary>A guess from the words, for a signature the engine sent without parts.</summary>
    public static IReadOnlyList<SignatureRun> Runs(string signature, CodeSymbolKind kind)
    {
        List<SignatureRun> runs = new();
        int depth = 0;
        int i = 0;
        while (i < signature.Length)
        {
            char c = signature[i];
            if (char.IsLetter(c) || c is '_' or '@')
            {
                int start = i;
                while (i < signature.Length && (char.IsLetterOrDigit(signature[i]) || signature[i] is '_' or '@'))
                {
                    i++;
                }

                string word = signature[start..i];
                char? next = NextNonSpace(signature, i);
                string token;
                if (Keywords.Contains(word))
                {
                    token = SyntaxToken.Keyword;
                }
                else if (depth > 0 && next is ',' or ')' or '=' or ']')
                {
                    token = SyntaxToken.Parameter;
                }
                else if (next is '(' && depth == 0)
                {
                    token = SyntaxToken.Method;
                }
                else if (next == '.' || (i < signature.Length && signature[i] == '.'))
                {
                    token = SyntaxToken.Namespace;
                }
                else if (depth == 0 && next is null or '{' && start > 0)
                {
                    token = SyntaxToken.For(kind);
                }
                else
                {
                    token = char.IsUpper(word[0]) ? SyntaxToken.Type : SyntaxToken.Text;
                }

                runs.Add(new SignatureRun(word, token));
                continue;
            }

            depth += c is '(' or '[' ? 1 : c is ')' or ']' ? -1 : 0;
            int punctuation = i;
            while (i < signature.Length && !(char.IsLetter(signature[i]) || signature[i] is '_' or '@'))
            {
                depth += i > punctuation && signature[i] is '(' or '[' ? 1 : i > punctuation && signature[i] is ')' or ']' ? -1 : 0;
                i++;
            }

            string text = signature[punctuation..i];
            runs.Add(new SignatureRun(text, text.Any(char.IsDigit) ? SyntaxToken.Number : SyntaxToken.Punctuation));
        }

        return Merge(runs);
    }

    private static char? NextNonSpace(string text, int from)
    {
        for (int i = from; i < text.Length; i++)
        {
            if (!char.IsWhiteSpace(text[i]) && text[i] != '<' && text[i] != '>' && text[i] != '?')
            {
                return text[i];
            }

            if (text[i] is '<' or '>')
            {
                return text[i];
            }
        }

        return null;
    }

    private static List<SignatureRun> Merge(List<SignatureRun> runs)
    {
        List<SignatureRun> merged = new();
        foreach (SignatureRun run in runs)
        {
            if (merged.Count > 0 && merged[^1].Token == run.Token)
            {
                merged[^1] = merged[^1] with { Text = merged[^1].Text + run.Text };
            }
            else
            {
                merged.Add(run);
            }
        }

        return merged;
    }
}
