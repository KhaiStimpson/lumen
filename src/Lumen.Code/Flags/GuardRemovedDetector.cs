using System.Text.RegularExpressions;
using Lumen.Domain;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Lumen.Code.Flags.RedFlags;

namespace Lumen.Code.Flags;

/// <summary>
/// Guard or validation removed: a data-annotation attribute, a <c>ModelState.IsValid</c> check, or a null or
/// argument guard removed with nothing (<c>ThrowIfNull</c>, <c>?.</c>, <c>??</c>) taking its place on the same
/// expression.
/// </summary>
public sealed partial class GuardRemovedDetector : IRedFlagDetector
{
    public IEnumerable<RedFlag> Detect(FlagFile file, FlagContext context)
    {
        if (!file.IsCSharp)
        {
            yield break;
        }

        List<string> added = file.Added.Select(l => l.Text).ToList();
        Dictionary<string, int> guarded = new(StringComparer.Ordinal);
        // Moved elsewhere in the file is not removed.
        foreach (DiffLine line in file.Removed.Where(l => !IsCommentLine(l.Text) && !file.HeadContains(RedFlag.Normalise(l.Text))))
        {
            if (Annotation().Match(line.Text) is { Success: true } annotation)
            {
                yield return new RedFlag(FlagKind.GuardRemoved, file.Path, DiffSide.Left, line.OldNumber!.Value, $"Validation attribute removed: {InlineCode(annotation.Value)}.");
            }
            else if (line.Text.Contains("ModelState.IsValid", StringComparison.Ordinal) && !added.Any(a => a.Contains("ModelState.IsValid", StringComparison.Ordinal)))
            {
                yield return new RedFlag(FlagKind.GuardRemoved, file.Path, DiffSide.Left, line.OldNumber!.Value, "`ModelState.IsValid` check removed.");
            }
            else if (NullGuard().Match(line.Text) is { Success: true } guard && IsGuard(file, line, guard) && StillUsed(file, line, guard.Groups["name"].Value) && !MovedToAnotherFile(file, line, context))
            {
                string name = guard.Groups["name"].Value;
                string escaped = Regex.Escape(name);
                bool replaced = added.Any(a => Regex.IsMatch(a, $@"{escaped}\s*\?[.\[]|{escaped}\s*\?\?|ThrowIfNull\(\s*{escaped}\b|{escaped}\s*(is|==|!=)\s*(not\s+)?null|{escaped}\s*is\s*\{{|!\s*[\w.]*Try\w*\(.*\bout\s+(var\s+|[\w<>?]+\s+)?{escaped}\b"));
                // One guard written over a few lines (`if (x is null)` then its `throw`) is one flag.
                bool sameGuard = guarded.TryGetValue(name, out int at) && line.OldNumber!.Value - at <= 3;
                guarded[name] = line.OldNumber!.Value;
                if (!replaced && !sameGuard)
                {
                    yield return new RedFlag(FlagKind.GuardRemoved, file.Path, DiffSide.Left, line.OldNumber!.Value, $"Null guard on `{name}` removed: {InlineCode(line.Text)}.");
                }
            }
        }
    }

    /// <summary>
    /// The guarded name is still used by the same member at head. A guard removed with everything it guarded (the
    /// member rewritten to call a service, the variable gone) protected nothing that is left.
    /// </summary>
    private static bool StillUsed(FlagFile file, DiffLine line, string name)
    {
        // A deleted file takes its guards with it.
        if (file.File.Kind == FileChangeKind.Deleted)
        {
            return false;
        }

        if (file.BaseTree is not { } baseTree || file.HeadTree is not { } headTree || line.OldNumber is not { } number)
        {
            return true;
        }

        string member = MemberAt(baseTree, number);
        string root = name.Split('.')[0];
        MemberDeclarationSyntax? now = headTree.GetRoot().DescendantNodes().OfType<MemberDeclarationSyntax>()
            .Where(m => m is MethodDeclarationSyntax or ConstructorDeclarationSyntax or PropertyDeclarationSyntax)
            .FirstOrDefault(m => member.Length > 0 && MemberAt(headTree, LineOf(m)) == member);
        return now is not null && now.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => i.Identifier.ValueText == root);
    }

    /// <summary>The whole guard statement (condition and body) added, word for word, in another changed file.</summary>
    private static bool MovedToAnotherFile(FlagFile file, DiffLine line, FlagContext context)
    {
        if (file.BaseTree is not { } tree || line.OldNumber is not { } number
            || tree.GetRoot().DescendantNodes().OfType<IfStatementSyntax>().FirstOrDefault(i => LineOf(i) == number) is not { } check)
        {
            return false;
        }

        string text = RedFlag.Normalise(check.ToString());
        return context.Files.Where(f => f != file && f.HeadTree is not null).Any(f =>
        {
            HashSet<int> added = f.Added.Select(l => l.NewNumber!.Value).ToHashSet();
            return f.HeadTree!.GetRoot().DescendantNodes().OfType<IfStatementSyntax>().Any(i => added.Contains(LineOf(i)) && RedFlag.Normalise(i.ToString()) == text);
        });
    }

    /// <summary>
    /// A null check is a guard when it exits: <c>if (x is null)</c> whose body returns, throws, continues or breaks.
    /// One that fills the value in (<c>if (x is null) x = new()</c>) is not. ThrowIf*, <c>?? throw</c> and
    /// <c>throw new ArgumentNullException</c> always are.
    /// </summary>
    private static bool IsGuard(FlagFile file, DiffLine line, Match guard)
    {
        if (!guard.Value.StartsWith("if", StringComparison.Ordinal))
        {
            return true;
        }

        if (file.BaseTree is not { } tree || line.OldNumber is not { } number)
        {
            return false;
        }

        IfStatementSyntax? check = tree.GetRoot().DescendantNodes().OfType<IfStatementSyntax>().FirstOrDefault(i => LineOf(i) == number);
        return check?.Statement switch
        {
            BlockSyntax block => block.Statements.LastOrDefault() is ReturnStatementSyntax or ThrowStatementSyntax or ContinueStatementSyntax or BreakStatementSyntax,
            ReturnStatementSyntax or ThrowStatementSyntax or ContinueStatementSyntax or BreakStatementSyntax => true,
            _ => false,
        };
    }

    [GeneratedRegex(@"\[\s*(Required|StringLength|MaxLength|MinLength|Range|RegularExpression|EmailAddress|Phone|Url|CreditCard|Compare|Length|AllowedValues|DeniedValues)\b[^\]]*\]")]
    private static partial Regex Annotation();

    [GeneratedRegex(@"if\s*\(\s*(?<name>[\w.]+)\s*(==\s*null|is\s+null)\s*\)|ThrowIf(Null|NullOrEmpty|NullOrWhiteSpace)\(\s*(?<name>[\w.]+)|throw\s+new\s+ArgumentNullException\(\s*nameof\(\s*(?<name>[\w.]+)\s*\)|(?<name>[\w.]+)\s*\?\?\s*throw\b")]
    private static partial Regex NullGuard();
}
