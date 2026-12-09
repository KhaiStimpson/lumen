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
        DiffEditor editor = new DiffEditor { Diff = document };
        Window window = new Window { Width = width, Height = height, Content = editor };
        window.Show();
        await Fixture.PumpAsync(10);
        return new EditorHost(window, editor);
    }

    /// <summary>One hunk of (kind, old, new, text) lines.</summary>
    public static FileDiff Diff(string path, params (DiffLineKind Kind, int Old, int New, string Text)[] lines)
    {
        DiffHunk hunk = new DiffHunk { Header = "@@ -1 +1 @@" };
        foreach ((DiffLineKind kind, int old, int @new, string text) in lines)
        {
            hunk.Lines.Add(new DiffLine { Kind = kind, OldNumber = old, NewNumber = @new, Text = text });
        }

        FileDiff diff = new FileDiff { Path = path };
        diff.Hunks.Add(hunk);
        return diff;
    }

    /// <summary>A whole file as context lines (what the full-file view shows for an unchanged file).</summary>
    public static DiffDocument FullFile(string path, string text)
    {
        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        FileDiff diff = Diff(path, (DiffLineKind.Context, 1, 1, lines[0]));
        return DiffDocument.Build(diff, Array.Empty<CardAnchor>(), text);
    }

    /// <summary>The colour of one pixel of the rendered window.</summary>
    public Color PixelAt(Point point)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using WriteableBitmap frame = Window.CaptureRenderedFrame()!;
        double scale = frame.PixelSize.Width / Window.Bounds.Width;
        int x = (int)(point.X * scale);
        int y = (int)(point.Y * scale);
        byte[] buffer = new byte[4];
        GCHandle handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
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
        using WriteableBitmap? frame = Window.CaptureRenderedFrame();
        frame!.Save(Path.Combine(AppSession.ScreensDirectory, name), new PngBitmapEncoderOptions());
    }

    public void Dispose() => Window.Close();
}
