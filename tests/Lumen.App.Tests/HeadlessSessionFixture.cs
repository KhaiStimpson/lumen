using Avalonia.Headless;

[assembly: AssemblyFixture(typeof(Lumen.App.Tests.HeadlessSessionFixture))]

namespace Lumen.App.Tests;

/// <summary>
/// Starts the headless app before any test. Avalonia's UI thread is whichever thread touches it first, and the plain
/// facts run alongside the window tests: one of them getting there first fails every window test after it.
/// </summary>
public sealed class HeadlessSessionFixture : IAsyncLifetime
{
    public async ValueTask InitializeAsync() =>
        await HeadlessUnitTestSession.GetOrStartForAssembly(typeof(HeadlessSessionFixture).Assembly).Dispatch(() => { }, CancellationToken.None);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
