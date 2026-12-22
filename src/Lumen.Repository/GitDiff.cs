namespace Lumen.Repository;

/// <summary>How every diff the parser reads is asked for: nothing in the user's git settings may change its shape.</summary>
internal static class GitDiff
{
    public static List<string> Arguments(string from, string to, bool ignoreWhitespace = false, IEnumerable<string>? paths = null)
    {
        List<string> args =
        [
            "-c", "diff.suppressBlankEmpty=false",
            "diff", "--no-color", "--no-ext-diff", "--no-textconv", "--no-relative",
            "--src-prefix=a/", "--dst-prefix=b/", "--full-index", "-M", "-U3",
        ];
        if (ignoreWhitespace)
        {
            args.Add("-w");
        }

        return [.. args, from, to, "--", .. paths ?? []];
    }
}
