using Lumen.Contracts;
using Lumen.Domain;

namespace Lumen.Engine.Tests;

public class EngineOptionsTests
{
    [Fact]
    public void TheArgumentsTheAppPassesAreRead()
    {
        EngineOptions options = EngineOptions.FromArgs(["--pipe", "test-pipe", "--parent-pid", "1234", "--data-dir", "D:/data"]);

        Assert.Equal(("test-pipe", 1234, "D:/data"), (options.PipeName, options.ParentProcessId, options.DataDirectory));
    }

    [Theory]
    [InlineData()]
    [InlineData("--pipe")]
    [InlineData("--parent-pid", "soon")]
    [InlineData("--unknown", "x")]
    public void MissingOrUnreadableValuesKeepTheDefaults(params string[] args)
    {
        EngineOptions options = EngineOptions.FromArgs(args);

        Assert.Equal((EngineEndpoint.DefaultName, (int?)null, ReviewDataPaths.Root), (options.PipeName, options.ParentProcessId, options.DataDirectory));
    }
}
