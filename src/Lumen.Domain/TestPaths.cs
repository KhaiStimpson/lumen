namespace Lumen.Domain;

/// <summary>Whether a repository path is test code, by folder or file name.</summary>
public static class TestPaths
{
    public static bool IsTest(string path)
    {
        string[] segments = path.Split('/');
        return segments.Any(s =>
                   s.Equals("tests", StringComparison.OrdinalIgnoreCase) ||
                   s.Equals("test", StringComparison.OrdinalIgnoreCase) ||
                   s.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase) ||
                   s.EndsWith(".Test", StringComparison.OrdinalIgnoreCase)) ||
               path.EndsWith("Tests.cs", StringComparison.Ordinal) ||
               (Path.GetExtension(path).ToLowerInvariant() is ".ts" or ".tsx" or ".jsx" or ".mts" or ".cts" && (IsNamedTest(path) || segments[..^1].Any(s => s is "__tests__" or "__mocks__")));
    }

    /// <summary>"OrdersPage.test.tsx", "orders.spec.ts": the names test runners look for in TypeScript.</summary>
    public static bool IsNamedTest(string path) =>
        Path.GetFileNameWithoutExtension(path) is var name && (name.EndsWith(".test", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".spec", StringComparison.OrdinalIgnoreCase));
}
