using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Lumen.App.ViewModels;

namespace Lumen.App;

/// <summary>
/// Development aid (<c>--capture dir --capture-script slice,fold,flag</c>): drives the real app through a few states
/// and renders each to a PNG, so UI changes can be reviewed without a human at the keyboard.
/// </summary>
internal static class DevCapture
{
    public static async Task RunAsync(Window window, MainWindowViewModel viewModel, string directory, string? script)
    {
        Directory.CreateDirectory(directory);
        DateTime deadline = App.Time.GetUtcNow().UtcDateTime.AddSeconds(90);
        while (App.Time.GetUtcNow().UtcDateTime < deadline && viewModel.PullRequest is not { IsAnalysing: false } && viewModel.PullRequest?.Error is null
               && !(viewModel.IsHome && !viewModel.Home.IsLoading))
        {
            await Task.Delay(200).ConfigureAwait(true);
        }

        await Task.Delay(900).ConfigureAwait(true);
        string[] steps = (script ?? "files").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // A script with "shot:name" steps saves only those, under their names (the screenshot set is one script).
        bool named = steps.Any(s => s.StartsWith("shot:", StringComparison.Ordinal));
        for (int i = 0; i < steps.Length; i++)
        {
            if (steps[i].StartsWith("shot:", StringComparison.Ordinal))
            {
                await Task.Delay(300).ConfigureAwait(true);
                Save(window, Path.Combine(directory, $"{Sanitise(steps[i]["shot:".Length..])}.png"));
                continue;
            }

            await ApplyAsync(viewModel, steps[i]).ConfigureAwait(true);
            await DevCaptureCodeArea.ApplyAsync(window, viewModel, steps[i]).ConfigureAwait(true);
            await DevCaptureNavigation.ApplyAsync(window, viewModel, steps[i]).ConfigureAwait(true);
            await DevCaptureReferences.ApplyAsync(window, viewModel, steps[i]).ConfigureAwait(true);
            await DevCaptureFeedback.ApplyAsync(viewModel, steps[i]).ConfigureAwait(true);
            await Task.Delay(named ? 400 : 900).ConfigureAwait(true);

            // "size:" and theme steps only set things up; everything else is a state worth a picture.
            if (!named && !steps[i].StartsWith("size:", StringComparison.Ordinal) && steps[i] is not ("dark" or "light" or "nocapture" or "symbols"))
            {
                Save(window, Path.Combine(directory, $"{i + 1:00}-{Sanitise(steps[i])}.png"));
            }
        }

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }

    private static string Sanitise(string step) =>
        string.Concat(step.Select(c => char.IsLetterOrDigit(c) || c is '-' or '.' ? c : '-'));

    /// <summary>
    /// Capture steps for slices and tracking: <c>slice</c>, <c>slice:N</c> (the Nth slice), <c>slicefile:name</c>, <c>nextslice</c>,
    /// <c>files</c> (the file tree), <c>fold</c> (open the current file's folds), <c>slicefolds</c>, <c>flag</c> (the
    /// next flag), <c>mark</c> (press Mark reviewed), <c>since</c> (since my last look), <c>all</c>, <c>pane</c> (toggle
    /// the right pane), <c>unlinked</c>, <c>shared</c>, <c>group</c>, <c>supporting</c>, <c>mechanical</c>, <c>testsone</c> / <c>testswith</c> (where tests go). Review client: <c>inbox</c>,
    /// <c>open</c>, <c>local</c> (open the first local branch), <c>conversation</c>, <c>commits</c>, <c>checks</c>, <c>thread</c>, <c>draft</c>, <c>tray</c> / <c>review</c> (the Review tab), <c>dossier</c> (wait for its callers), <c>dossiercomment</c>, <c>label:MustFix</c>, <c>addcomment</c>, <c>summary:text</c>, <c>submit</c>, <c>keys</c>,
    /// <c>split</c>, <c>find</c>, <c>palette</c>, <c>file:name</c>. Setup: <c>dark</c>, <c>light</c>, <c>size:WxH</c>.
    /// <c>shot:name</c> saves the window as <c>name.png</c>; a script with any shot step saves only at those.
    /// Code area steps are in <see cref="DevCaptureCodeArea"/> (reading comfort) and <see cref="DevCaptureNavigation"/>;
    /// Feedback's in <see cref="DevCaptureFeedback"/>.
    /// </summary>
    private static async Task ApplyAsync(MainWindowViewModel viewModel, string step)
    {
        PullRequestViewModel? pr = viewModel.PullRequest;
        switch (step)
        {
            case "home" or "inbox":
                await viewModel.GoHomeCommand.ExecuteAsync(null).ConfigureAwait(true);
                break;
            case "open" when viewModel.Home.AllItems.FirstOrDefault() is { } item:
                await viewModel.OpenAsync(item.Reference).ConfigureAwait(true);
                await Task.Delay(1500).ConfigureAwait(true);
                break;
            case "local" when viewModel.Home.LocalBranches.FirstOrDefault() is { } branch:
                await viewModel.Home.OpenLocalItemCommand.ExecuteAsync(branch).ConfigureAwait(true);
                await Task.Delay(1500).ConfigureAwait(true);
                break;
            case "generated" when pr is not null:
                pr.ToggleGenerated();
                break;

            // Slices, folds, flags and marks.
            case "slice" when pr is { Slices.HasSlices: true }:
                pr.ShowSlices();
                break;
            case var s when s.StartsWith("slice:", StringComparison.Ordinal) && pr is not null
                            && int.TryParse(s["slice:".Length..], out int n) && n >= 1 && n <= pr.Slices.All.Count:
                await pr.Slices.SelectSliceAsync(pr.Slices.All[n - 1]).ConfigureAwait(true);
                break;
            case var s when s.StartsWith("slicefile:", StringComparison.Ordinal) && pr?.Slices.CurrentSlice is { } current:
                await pr.Slices.SelectSliceFileAsync(current.Files.FirstOrDefault(f => f.Name == s["slicefile:".Length..])).ConfigureAwait(true);
                break;
            case "testsone" when pr is not null:
                pr.Slices.TestsInOneSlice = true;
                break;
            case "testswith" when pr is not null:
                pr.Slices.TestsInOneSlice = false;
                break;
            case "nextslice" when pr is not null:
                await pr.Slices.NextSliceAsync().ConfigureAwait(true);
                break;
            case "nextfile" when pr is not null:
                await pr.NextFileAsync().ConfigureAwait(true);
                break;
            case "shared" when pr?.Slices.All.FirstOrDefault(x => x.IsShared) is { } shared:
                await pr.Slices.SelectSliceAsync(shared).ConfigureAwait(true);
                break;
            case "group" when pr?.Slices.All.FirstOrDefault(x => x.IsGroup) is { } group:
                await pr.Slices.SelectSliceAsync(group).ConfigureAwait(true);
                break;
            case "supporting" when pr?.Slices.All.FirstOrDefault(x => x.IsSupporting) is { } supporting:
                await pr.Slices.SelectSliceAsync(supporting).ConfigureAwait(true);
                break;
            case "unlinked" when pr?.Slices.All.FirstOrDefault(x => x.IsUnlinked) is { } unlinked:
                await pr.Slices.SelectSliceAsync(unlinked).ConfigureAwait(true);
                break;
            case "deleted" when pr?.Slices.All.FirstOrDefault(x => x.IsDeleted) is { } deleted:
                await pr.Slices.SelectSliceAsync(deleted).ConfigureAwait(true);
                break;
            case "mechanical" when pr?.Slices.All.FirstOrDefault(x => x.IsMechanicalOnly) is { } mechanical:
                await pr.Slices.SelectSliceAsync(mechanical).ConfigureAwait(true);
                break;
            case "fold" when pr is not null:
                pr.ToggleFileFolds();
                break;
            case "slicefolds" when pr is not null:
                pr.OpenSliceFolds();
                break;
            case "flag" when pr is not null:
                await pr.Slices.NextFlagAsync().ConfigureAwait(true);
                break;
            case "mark" when pr is not null:
                await pr.Slices.MarkSliceReviewedAsync().ConfigureAwait(true);
                break;
            case "since" when pr is not null:
                pr.Slices.ShowSinceLastLook = true;
                await Task.Delay(800).ConfigureAwait(true);
                break;
            case "all" when pr is not null:
                pr.Slices.ShowSinceLastLook = false;
                await pr.ClearScopeAsync().ConfigureAwait(true);
                break;
            case "pane" when pr is not null:
                pr.ToggleRightPane();
                break;
            case "slicing" when pr is not null:
                // What a big change shows before its slices arrive: the file list, with slicing under way.
                if (!pr.ShowsFileTree)
                {
                    pr.ToggleFileList();
                }

                await pr.ApplyAsync(new Contracts.PullRequestEvent
                {
                    Progress = new Contracts.AnalysisProgress { Stage = SlicesViewModel.SlicesStage, Message = "Building feature slices: linking files…" },
                }).ConfigureAwait(true);
                await Task.Delay(2200).ConfigureAwait(true);
                break;

            // Review client states.
            case "conversation" when pr is not null:
                pr.ShowTab(PullRequestTab.Conversation);
                break;
            case "commits" when pr is not null:
                pr.ShowTab(PullRequestTab.Commits);
                break;
            case "checks" when pr is not null:
                pr.ShowTab(PullRequestTab.Checks);
                break;
            case "files" when pr is not null:
                pr.ShowFiles();
                break;
            case "thread" when pr is not null:
                await pr.NextThreadAsync().ConfigureAwait(true);
                break;
            case "draft" when pr?.CurrentDiff?.Rows.FirstOrDefault(r => r.Kind == Diff.DiffRowKind.Added) is { } row:
                pr.StartLineComment(Diff.LineSide.Right, row.NewNumber)?.Body = "A comment written in the gutter composer.";
                break;
            case "tray" or "review" when pr is not null:
                pr.IsTrayOpen = !pr.IsTrayOpen;
                break;

            // The Dossier and submitting.
            case "dossier" when pr is not null:
                pr.ShowDossier();
                for (int waited = 0; waited < 60 && (pr.Dossier.DossierCallersStatus == "Looking for callers…" || pr.CurrentSymbols.Path != pr.ShownPath); waited++)
                {
                    await Task.Delay(500).ConfigureAwait(true);
                }

                break;
            case "dossiercomment" when pr is not null:
                pr.Dossier.StartDossierComment();
                break;
            case var s when s.StartsWith("label:", StringComparison.Ordinal) && pr?.Dossier.DossierComposer is { } composer:
                composer.SetLabel(s["label:".Length..]);
                break;
            case "addcomment" when pr is not null:
                await pr.Dossier.AddDossierCommentAsync().ConfigureAwait(true);
                break;
            case var s when s.StartsWith("summary:", StringComparison.Ordinal) && pr is not null:
                pr.ReviewSummary = s["summary:".Length..];
                break;
            case "submit" when pr is not null:
                pr.OpenSubmit();
                break;
            case "keys" when pr is not null:
                pr.ToggleKeys();
                break;
            case "split" when pr is not null:
                pr.ToggleSplitView();
                break;
            case "find" when pr is not null:
                pr.Find.OpenFind();
                pr.Find.FindQuery = "Order";
                break;
            case "palette":
                viewModel.Palette.Open();
                break;
            case "dark" when Application.Current is { } app:
                app.RequestedThemeVariant = ThemeVariant.Dark;
                break;
            case "light" when Application.Current is { } app:
                app.RequestedThemeVariant = ThemeVariant.Light;
                break;
            case var s when s.StartsWith("size:", StringComparison.Ordinal)
                            && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } main }:
                string[] parts = s["size:".Length..].Split('x');
                main.Width = double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
                main.Height = double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                break;
            case var s when s.StartsWith("file:", StringComparison.Ordinal) && pr is not null:
                string name = s["file:".Length..];
                if (pr.Files.FirstOrDefault(f => f.Name == name) is { } file)
                {
                    await pr.SelectFileAsync(file).ConfigureAwait(true);
                }

                break;
        }
    }

    public static void Save(Control control, string path)
    {
        Size size = control.Bounds.Size;
        double scale = TopLevel.GetTopLevel(control)?.RenderScaling ?? 1;
        PixelSize pixels = new((int)(size.Width * scale), (int)(size.Height * scale));
        Vector dpi = new(96 * scale, 96 * scale);
        using RenderTargetBitmap bitmap = new(pixels, dpi);
        bitmap.Render(control);

        // The command palette is a popup (its own top level), which rendering the window leaves out: draw it on top
        // where it stands, so Ctrl+T and the palette show in a capture.
        if (control is Window window && window.FindControl<Avalonia.Controls.Primitives.Popup>("PalettePopup") is { IsOpen: true, Child: { } child, PlacementTarget: { } target }
            && target.TranslatePoint(new Point(0, target.Bounds.Height + 6), window) is { } below && child.Bounds.Width > 0)
        {
            // On screen the popup may run past the window's edge; in a picture it is kept inside it.
            Point at = new(Math.Max(8, Math.Min(below.X, size.Width - child.Bounds.Width - 8)), below.Y);
            using RenderTargetBitmap popup = new(new PixelSize((int)(child.Bounds.Width * scale), (int)(child.Bounds.Height * scale)), dpi);
            popup.Render(child);
            using RenderTargetBitmap composed = new(pixels, dpi);
            using (DrawingContext context = composed.CreateDrawingContext())
            {
                context.DrawImage(bitmap, new Rect(size));
                context.DrawImage(popup, new Rect(at, child.Bounds.Size));
            }

            composed.Save(path, new PngBitmapEncoderOptions());
            return;
        }

        bitmap.Save(path, new PngBitmapEncoderOptions());
    }
}
