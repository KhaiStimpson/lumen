namespace Lumen.Code;

/// <summary>The attributes that make a method a test, in xUnit, NUnit and MSTest.</summary>
internal static class TestAttributes
{
    private static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "Fact", "Theory", "Test", "TestMethod", "TestCase", "DataTestMethod", "SkippableFact", "SkippableTheory",
    };

    public static bool Contains(string attribute) => Names.Contains(attribute);
}
