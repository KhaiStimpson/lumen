using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Lumen.App.Diff;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.App.Views;

namespace Lumen.App.Tests;

/// <summary>A closed review goes, with its view and every card it had on screen.</summary>
public sealed class ClosedReviewTests
{
    [AvaloniaFact]
    public async Task AClosedReviewWithThreadsOnScreenIsReleased()
    {
        string settings = Path.Combine(Path.GetTempPath(), "lumen-app-tests", $"{Guid.NewGuid():N}.json");
        MainWindowViewModel shell = new(Fixture.CreateSource(), new AppSettings { PullRequestModes = { [Fixture.Reference] = nameof(ReviewMode.Review) } }, settings);
        MainWindow window = new() { DataContext = shell };
        window.Show();
        try
        {
            (WeakReference review, WeakReference view, WeakReference card) = await ReadThreadsAndLeaveAsync(shell, window);

            await Fixture.WaitUntilAsync(() =>
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                return !review.IsAlive && !view.IsAlive && !card.IsAlive;
            });
        }
        finally
        {
            window.Close();
            File.Delete(settings);
        }
    }

    [AvaloniaFact]
    public async Task ASnippetColoursItsCodeOnlyWhileItIsInTheWindow()
    {
        TextEditorHost host = new("class Order { }");
        Assert.False(host.Syntax.IsRunning);
        Window window = new() { Width = 300, Height = 200, Content = host.Editor };
        window.Show();
        await Fixture.PumpAsync();
        Assert.True(host.Syntax.IsRunning);

        window.Content = null;
        Assert.False(host.Syntax.IsRunning);

        window.Content = host.Editor;
        Assert.True(host.Syntax.IsRunning);
        window.Close();
    }

    [AvaloniaFact]
    public async Task TheClosedPaletteHoldsNothing()
    {
        await using AppSession session = await AppSession.OpenAsync();
        session.ViewModel.Palette.Open();
        Assert.NotEmpty(session.ViewModel.Palette.Items);

        session.ViewModel.Palette.Close();

        Assert.False(session.ViewModel.Palette.IsOpen);
        Assert.Empty(session.ViewModel.Palette.Items);
        Assert.Null(session.ViewModel.Palette.Selected);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(WeakReference Review, WeakReference View, WeakReference Card)> ReadThreadsAndLeaveAsync(MainWindowViewModel shell, MainWindow window)
    {
        await shell.OpenAsync(Fixture.Reference);
        PullRequestViewModel pr = shell.PullRequest!;
        await Fixture.WaitUntilAsync(() => !pr.IsAnalysing && pr.Threads.Count > 0);
        await pr.SelectFileAsync(pr.Files.Single(f => f.Path == pr.Threads.Single(t => t.IsOutdated).Path));
        await Fixture.WaitUntilAsync(() => window.GetVisualDescendants().OfType<ThreadCardView>().Any(c => c.IsEffectivelyVisible));
        PullRequestView view = window.GetVisualDescendants().OfType<PullRequestView>().Single();
        ThreadCardView card = window.GetVisualDescendants().OfType<ThreadCardView>().First();

        await shell.GoHomeCommand.ExecuteAsync(null);
        await Fixture.PumpAsync();
        return (new WeakReference(pr), new WeakReference(view), new WeakReference(card));
    }

    private sealed class TextEditorHost
    {
        public TextEditorHost(string code)
        {
            Editor = new AvaloniaEdit.TextEditor { Document = new AvaloniaEdit.Document.TextDocument(code) };
            Syntax = new SyntaxHighlighting(Editor);
            Syntax.SetLanguage("Order.cs");
        }

        public AvaloniaEdit.TextEditor Editor { get; }

        public SyntaxHighlighting Syntax { get; }
    }
}
