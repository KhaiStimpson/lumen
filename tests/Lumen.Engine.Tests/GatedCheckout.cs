using Lumen.Domain;

namespace Lumen.Engine.Tests;

/// <summary>A checkout whose git can be made to wait, as a clone on a slow network does.</summary>
internal sealed class GatedCheckout(IPullRequestCheckout inner) : IPullRequestCheckout
{
    /// <summary>Closed until the test completes it; open when null.</summary>
    public TaskCompletionSource? Diff { get; set; }

    public TaskCompletionSource? BaseListing { get; set; }

    public TaskCompletionSource? BaseFile { get; set; }

    /// <summary>Released each time something starts to wait.</summary>
    public SemaphoreSlim Waiting { get; } = new(0);

    public string RootPath => inner.RootPath;

    public string BaseSha => inner.BaseSha;

    public string HeadSha => inner.HeadSha;

    public string MergeBaseSha => inner.MergeBaseSha;

    public async Task<string> GetDiffAsync(CancellationToken cancellationToken)
    {
        await PassAsync(Diff);
        return await inner.GetDiffAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<string>?> ListBaseFilesAsync(CancellationToken cancellationToken)
    {
        await PassAsync(BaseListing);
        return await inner.ListBaseFilesAsync(cancellationToken);
    }

    public async Task<string?> ReadBaseFileAsync(string path, CancellationToken cancellationToken)
    {
        await PassAsync(BaseFile);
        return await inner.ReadBaseFileAsync(path, cancellationToken);
    }

    public Task<string?> ReadHeadFileAsync(string path, CancellationToken cancellationToken) => inner.ReadHeadFileAsync(path, cancellationToken);

    private async Task PassAsync(TaskCompletionSource? gate)
    {
        if (gate is not null)
        {
            Waiting.Release();
            await gate.Task;
        }
    }
}
