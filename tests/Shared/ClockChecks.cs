using Xunit;

namespace Lumen.TestSupport;

/// <summary>
/// Checks on how long something took. A busy CI machine fails them with nothing wrong, so they only count when asked
/// for: set LUMEN_CLOCK_CHECKS=1 on a quiet machine. The rest of the test runs everywhere.
/// </summary>
internal static class ClockChecks
{
    public static void True(bool condition, string message)
    {
        if (Environment.GetEnvironmentVariable("LUMEN_CLOCK_CHECKS") == "1")
        {
            Assert.True(condition, message);
        }
    }
}
