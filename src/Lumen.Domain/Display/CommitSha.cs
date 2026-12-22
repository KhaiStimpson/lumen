namespace Lumen.Domain.Display;

public static class CommitSha
{
    /// <summary>The first seven characters, as GitHub shows a commit.</summary>
    public static string Abbreviate(string sha) => sha.Length > 7 ? sha[..7] : sha;
}
