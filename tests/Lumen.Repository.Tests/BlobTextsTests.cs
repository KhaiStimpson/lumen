using System.Runtime.CompilerServices;
using System.Text;
using Lumen.Domain;

namespace Lumen.Repository.Tests;

public sealed class BlobTextsTests : IAsyncLifetime
{
    private TestRemote _remote = null!;

    public async ValueTask InitializeAsync() => _remote = await TestRemote.CreateAsync();

    public ValueTask DisposeAsync()
    {
        _remote.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task AFileTheChangeLeavesAloneIsTheSameStringOnBothSidesAndInEveryRead()
    {
        GitRepositoryWorkspace workspace = new(_remote.Options());
        IPullRequestCheckout checkout = await workspace.CheckoutAsync(TestRemote.Key, _remote.BaseSha, _remote.HeadSha, null, TestContext.Current.CancellationToken);
        IReadOnlyList<string> paths = await checkout.ListHeadFilesAsync(TestContext.Current.CancellationToken);

        IReadOnlyDictionary<string, string> head = await checkout.ReadHeadFilesAsync(paths, TestContext.Current.CancellationToken);
        IReadOnlyDictionary<string, string> again = await checkout.ReadHeadFilesAsync(paths, TestContext.Current.CancellationToken);
        IReadOnlyDictionary<string, string> mergeBase = await checkout.ReadBaseFilesAsync(paths, TestContext.Current.CancellationToken);

        Assert.All(head, file => Assert.Same(file.Value, again[file.Key]));
        List<string> unchanged = [.. head.Keys.Where(p => mergeBase.TryGetValue(p, out string? text) && text == head[p])];
        Assert.NotEmpty(unchanged);
        Assert.All(unchanged, path => Assert.Same(head[path], mergeBase[path]));
        Assert.Contains(head, file => mergeBase.TryGetValue(file.Key, out string? text) && text != file.Value);
    }

    [Fact]
    public void TheFirstTextForAnIdIsTheOneEverybodyGets()
    {
        BlobTexts texts = new();
        string first = new('a', 10);

        Assert.Same(first, texts.Share("id", first));
        Assert.Same(first, texts.Share("id", new string('a', 10)));
        Assert.True(texts.TryGet("id", out string? held));
        Assert.Same(first, held);
        Assert.False(texts.TryGet("other", out _));
    }

    [Fact]
    public void TextsNobodyHoldsAreReleasedAndTheirIdsForgotten()
    {
        BlobTexts texts = new();
        string kept = texts.Share("kept", new string('k', 10));
        ShareAndDrop(texts, 4_000);
        GC.Collect();
        ShareAndDrop(texts, 200);

        Assert.InRange(texts.Count, 1, 300);
        Assert.False(texts.TryGet("dropped 0 of 4000", out _));
        Assert.True(texts.TryGet("kept", out string? held));
        Assert.Same(kept, held);
    }

    [Fact]
    public void BytesAreDecodedAsAFileOnDiskIsWhateverTheyHold()
    {
        string file = Path.Combine(_remote.Root, "bytes.txt");
        Random random = new(20261224);
        byte[][] marks = [[], [0xEF, 0xBB, 0xBF], [0xFF, 0xFE], [0xFE, 0xFF], [0xFF, 0xFE, 0, 0], [0, 0, 0xFE, 0xFF], [0xEF, 0xBB], [0xFF], [0xFE], [0]];
        foreach (byte[] mark in marks)
        {
            foreach (int length in (int[])[0, 1, 2, 3, 4, 5, 1023, 1024, 1025, 9_000])
            {
                byte[] noise = new byte[length];
                random.NextBytes(noise);
                byte[] prose = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("naïve 漢字 🙂\r\n", (length / 20) + 1)))[..length];
                foreach (byte[] body in (byte[][])[noise, prose])
                {
                    byte[] bytes = [.. mark, .. body];
                    File.WriteAllBytes(file, bytes);

                    // A longer buffer, as the reader's is: what is past the count isn't part of the file.
                    Assert.Equal(File.ReadAllText(file), BlobTexts.Decode([.. bytes, 0x41, 0x42], bytes.Length));
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ShareAndDrop(BlobTexts texts, int count)
    {
        for (int i = 0; i < count; i++)
        {
            texts.Share($"dropped {i} of {count}", new string('d', 10));
        }
    }
}
