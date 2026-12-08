using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Lumen.App.Diff;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>A bare <see cref="DiffEditor"/> in a headless window, for reading-comfort tests that need no review.</summary>
internal sealed class EditorHost : IDisposable
{
    private EditorHost(Window window, DiffEditor editor)
    {
        Window = window;
        Editor = editor;
    }

    public Window Window { get; }

    public DiffEditor Editor { get; }

    public static async Task<EditorHost> OpenAsync(DiffDocument document, double width = 900, double height = 600)
    {
        var editor = new DiffEditor { Diff = document };
        var window = new Window { Width = width, Height = height, Content = editor };
        window.Show();
        await Fixture.PumpAsync(10);
        return new EditorHost(window, editor);
    }

    /// <summary>One hunk of (kind, old, new, text) lines.</summary>
    public static FileDiff Diff(string path, params (DiffLineKind Kind, int Old, int New, string Text)[] lines)
    {
        var hunk = new DiffHunk { Header = "@@ -1 +1 @@" };
        foreach (var (kind, old, @new, text) in lines)
        {
            hunk.Lines.Add(new DiffLine { Kind = kind, OldNumber = old, NewNumber = @new, Text = text });
        }

        var diff = new FileDiff { Path = path };
        diff.Hunks.Add(hunk);
        return diff;
    }

    /// <summary>A whole file as context lines (what the full-file view shows for an unchanged file).</summary>
    public static DiffDocument FullFile(string path, string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var diff = Diff(path, (DiffLineKind.Context, 1, 1, lines[0]));
        return DiffDocument.Build(diff, Array.Empty<CardAnchor>(), text);
    }

    /// <summary>The colour of one pixel of the rendered window.</summary>
    public Color PixelAt(Point point)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = Window.CaptureRenderedFrame()!;
        var scale = frame.PixelSize.Width / Window.Bounds.Width;
        var x = (int)(point.X * scale);
        var y = (int)(point.Y * scale);
        var buffer = new byte[4];
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            frame.CopyPixels(new PixelRect(x, y, 1, 1), handle.AddrOfPinnedObject(), 4, 4);
        }
        finally
        {
            handle.Free();
        }

        return frame.Format == PixelFormat.Rgba8888
            ? Color.FromArgb(buffer[3], buffer[0], buffer[1], buffer[2])
            : Color.FromArgb(buffer[3], buffer[2], buffer[1], buffer[0]);
    }

    public void Capture(string name)
    {
        Directory.CreateDirectory(AppSession.ScreensDirectory);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = Window.CaptureRenderedFrame();
        frame!.Save(Path.Combine(AppSession.ScreensDirectory, name), new PngBitmapEncoderOptions());
    }

    public void Dispose() => Window.Close();
}
