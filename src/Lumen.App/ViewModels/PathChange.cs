namespace Lumen.App.ViewModels;

/// <summary>
/// A rename's two paths split into the shared head, the differing middle and the shared tail, by path segment:
/// <c>src/Retry/Policy.cs → src/Policies/Policy.cs</c> differs only in <c>Retry/</c> vs <c>Policies/</c>.
/// </summary>
public sealed record PathChange(string Head, string OldMiddle, string NewMiddle, string Tail)
{
    public static PathChange Between(string oldPath, string newPath)
    {
        string[] a = oldPath.Split('/');
        string[] b = newPath.Split('/');
        int head = 0;
        while (head < Math.Min(a.Length, b.Length) - 1 && a[head] == b[head])
        {
            head++;
        }

        int tail = 0;
        while (tail < Math.Min(a.Length, b.Length) - head && a[^(tail + 1)] == b[^(tail + 1)])
        {
            tail++;
        }

        static string Join(IEnumerable<string> parts, bool trailing)
        {
            string joined = string.Join('/', parts);
            return trailing && joined.Length > 0 ? joined + "/" : joined;
        }

        // The tail is the file name onwards; everything before it keeps its slash.
        return new PathChange(
            Join(a.Take(head), trailing: true),
            Join(a.Skip(head).Take(a.Length - head - tail), trailing: tail > 0),
            Join(b.Skip(head).Take(b.Length - head - tail), trailing: tail > 0),
            Join(a.Skip(a.Length - tail), trailing: false));
    }

    public string OldPath => Head + OldMiddle + Tail;

    public string NewPath => Head + NewMiddle + Tail;
}
