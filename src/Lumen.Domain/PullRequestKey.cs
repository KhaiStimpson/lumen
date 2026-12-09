namespace Lumen.Domain;

public sealed record PullRequestKey(RepositoryRef Repository, int Number)
{
    public override string ToString() => $"{Repository.FullName}#{Number}";

    /// <summary>Parses "owner/repo#123", "owner/repo/pull/123" or a github.com pull request URL.</summary>
    public static bool TryParse(string? text, out PullRequestKey key)
    {
        key = null!;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string value = text.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out Uri? uri))
        {
            if (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
                !uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            value = uri.AbsolutePath.Trim('/');
        }

        string owner, name, number;
        int hash = value.IndexOf('#', StringComparison.Ordinal);
        if (hash > 0)
        {
            string[] repo = value[..hash].Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (repo.Length != 2)
            {
                return false;
            }

            (owner, name, number) = (repo[0], repo[1], value[(hash + 1)..]);
        }
        else
        {
            string[] parts = value.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4 || !parts[2].Equals("pull", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            (owner, name, number) = (parts[0], parts[1], parts[3]);
        }

        if (!int.TryParse(number, out int n) || n <= 0)
        {
            return false;
        }

        key = new PullRequestKey(new RepositoryRef(owner, name), n);
        return true;
    }
}
