using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Lumen.Code.Symbols;
using Lumen.Contracts;
using CodeFoldKind = Lumen.Contracts.CodeFoldKind;
using CodeSymbolKind = Lumen.Contracts.CodeSymbolKind;
using MemberLens = Lumen.Contracts.MemberLens;
using UsageKind = Lumen.Contracts.UsageKind;
using UsageSearch = Lumen.Contracts.UsageSearch;

namespace Lumen.Engine.Symbols;

/// <summary>
/// The symbol RPCs over a <see cref="SymbolSource"/>: request in, reply out. Shared
/// by the gRPC service and by app tests that answer symbol calls from a real workspace over a directory.
/// </summary>
public static class SymbolRequests
{
    public const string UnsupportedFileMessage = "No symbols for this kind of file.";

    public const string BaseSideMessage = "Symbols for the base side aren't available for this review.";

    public const string NoSymbolMessage = "Nothing to go to here.";

    public static async Task<FileSymbols> GetFileSymbolsAsync(SymbolSource source, FileSymbolsRequest request, CancellationToken ct)
    {
        FileSymbols reply = new() { Path = request.Path, Side = request.Side };
        using Answer answer = await ResolveAsync(source, request.Path, request.Side, ct).ConfigureAwait(false);
        if (answer.Queries is not { } queries)
        {
            reply.Status = answer.Status;
            reply.StatusMessage = answer.Message;
            return reply;
        }

        FileSemantics? file = await queries.FileAsync(request.Path, ct).ConfigureAwait(false);
        if (file is null)
        {
            reply.Status = SymbolStatus.NotAvailable;
            reply.StatusMessage = NotInWorkspace(request.Path, request.Side);
            return reply;
        }

        reply.Status = SymbolStatus.Ready;
        reply.Project = file.Project;
        reply.Classifications.AddRange(file.Classifications.Select(c =>
        {
            ClassifiedSpan span = new() { Line = c.Line, Column = c.Column, Length = c.Length, Classification = c.Classification };
            span.Modifiers.AddRange(c.Modifiers);
            return span;
        }));
        reply.Navigable.AddRange(file.Navigable.Select(n => new NavigableSpan
        {
            Line = n.Line,
            Column = n.Column,
            Length = n.Length,
            Kind = n.Target switch
            {
                NavigationTarget.Metadata => NavigationKind.Metadata,
                NavigationTarget.Link => NavigationKind.Link,
                _ => NavigationKind.Source,
            },
            Target = n.Place is null ? null : Location(n.Place, request.Side),
            Reason = n.Reason,
            Assembly = n.Assembly,
            SymbolKind = Kind(n.Kind),
        }));
        reply.Outline.AddRange(file.Outline.Select(o => new OutlineItem
        {
            Name = o.Name,
            Kind = Kind(o.Kind),
            Line = o.Line,
            Column = o.Column,
            Length = o.Length,
            EndLine = o.EndLine,
            Depth = o.Depth,
            Detail = o.Detail,
            Changed = o.Changed,
        }));
        reply.Folds.AddRange(file.Folds.Select(f => new FoldRange { StartLine = f.StartLine, EndLine = f.EndLine, Kind = (CodeFoldKind)(int)f.Kind, Label = f.Label }));
        return reply;
    }

    public static async Task<SymbolDefinitions> GetDefinitionAsync(SymbolSource source, SymbolAtRequest request, CancellationToken ct)
    {
        SymbolDefinitions reply = new();
        using Answer answer = await ResolveAsync(source, request.Path, request.Side, ct).ConfigureAwait(false);
        if (answer.Queries is not { } queries)
        {
            reply.Status = answer.Status;
            reply.StatusMessage = answer.Message;
            return reply;
        }

        IReadOnlyList<DefinitionResult> definitions = await queries.DefinitionAsync(request.Path, request.Line, request.Column, ct).ConfigureAwait(false);
        if (definitions.Count == 0)
        {
            (reply.Status, reply.StatusMessage) = await NoSymbolAsync(queries, request.Path, request.Side, ct).ConfigureAwait(false);
        }
        else
        {
            reply.Status = SymbolStatus.Ready;
        }

        reply.Definitions.AddRange(definitions.Select(d => new SymbolDefinition { Location = Location(d.Place, request.Side), InMetadata = d.InMetadata, Assembly = d.Assembly }));
        return reply;
    }

    public static async Task<SymbolHover> GetHoverAsync(SymbolSource source, SymbolAtRequest request, CancellationToken ct)
    {
        SymbolHover reply = new();
        using Answer answer = await ResolveAsync(source, request.Path, request.Side, ct).ConfigureAwait(false);
        if (answer.Queries is not { } queries)
        {
            reply.Status = answer.Status;
            reply.StatusMessage = answer.Message;
            return reply;
        }

        HoverResult? hover = await queries.HoverAsync(request.Path, request.Line, request.Column, ct).ConfigureAwait(false);
        if (hover is null)
        {
            (reply.Status, reply.StatusMessage) = await NoSymbolAsync(queries, request.Path, request.Side, ct).ConfigureAwait(false);
            return reply;
        }

        reply.Status = SymbolStatus.Ready;
        reply.Signature = hover.Signature;
        reply.Kind = Kind(hover.Kind);
        reply.KindLabel = hover.KindLabel;
        reply.Summary = hover.Documentation.Summary;
        reply.Parameters.AddRange(hover.Documentation.Parameters.Select(p => new HoverParameter { Name = p.Key, Text = p.Value }));
        reply.TypeParameters.AddRange(hover.Documentation.TypeParameters.Select(p => new HoverParameter { Name = p.Key, Text = p.Value }));
        reply.Returns = hover.Documentation.Returns;
        reply.Remarks = hover.Documentation.Remarks;
        reply.ContainingType = hover.ContainingType;
        reply.Namespace = hover.Namespace;
        reply.Assembly = hover.Assembly;
        reply.InMetadata = hover.InMetadata;
        reply.Definitions.AddRange(hover.Definitions.Select(d => Location(d, request.Side)));
        reply.LinkReason = hover.Link?.Reason ?? "";
        reply.Preview = hover.Link?.Preview ?? "";
        reply.SignatureParts.AddRange(hover.SignatureParts.Select(p => new SignaturePart { Text = p.Text, Classification = p.Classification }));
        return reply;
    }

    /// <summary>
    /// The FindUsages stream: a header naming the symbol, batches as documents are searched, and a last message with
    /// done = true. Cancelling <paramref name="ct"/> (the client closing the call) stops the search.
    /// </summary>
    public static async IAsyncEnumerable<UsagesUpdate> FindUsagesAsync(SymbolSource source, FindUsagesRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        using Answer answer = await ResolveAsync(source, request.Path, request.Side, ct).ConfigureAwait(false);
        if (answer.Queries is not { } queries)
        {
            yield return new UsagesUpdate { Status = answer.Status, StatusMessage = answer.Message, Done = true };
            yield break;
        }

        UsageSubject? subject = await queries.SubjectAtAsync(request.Path, request.Line, request.Column, ct).ConfigureAwait(false);
        if (subject is null)
        {
            (SymbolStatus none, string why) = await NoSymbolAsync(queries, request.Path, request.Side, ct).ConfigureAwait(false);
            yield return new UsagesUpdate { Status = none, StatusMessage = why, Done = true };
            yield break;
        }

        yield return new UsagesUpdate
        {
            Status = SymbolStatus.Ready,
            Symbol = subject.Signature,
            SymbolKind = Kind(subject.Kind),
        };

        Channel<UsagesUpdate> channel = Channel.CreateUnbounded<UsagesUpdate>(new UnboundedChannelOptions { SingleReader = true });
        SyncProgress<UsageProgress> progress = new(p =>
        {
            UsagesUpdate update = new() { Status = SymbolStatus.Ready, SearchedDocuments = p.Searched, TotalDocuments = p.Total };
            update.Usages.AddRange(p.Found.Select(u => Usage(u, request.Side)));
            channel.Writer.TryWrite(update);
        });
        Lumen.Code.Symbols.UsageSearch search = request.Search switch
        {
            UsageSearch.Implementations => Lumen.Code.Symbols.UsageSearch.Implementations,
            UsageSearch.Callers => Lumen.Code.Symbols.UsageSearch.Callers,
            UsageSearch.Bases => Lumen.Code.Symbols.UsageSearch.Bases,
            _ => Lumen.Code.Symbols.UsageSearch.References,
        };
        Task work = Task.Run(
            async () =>
            {
                try
                {
                    IReadOnlyList<Usage> result = await queries.UsagesAsync(subject, search, progress, ct).ConfigureAwait(false);
                    UsagesUpdate last = new() { Status = SymbolStatus.Ready, StatusMessage = await queries.NoteOnAsync(subject, ct).ConfigureAwait(false), Done = true };
                    last.FinalUsages.AddRange(result.Select(u => Usage(u, request.Side)));
                    last.SearchedDocuments = last.TotalDocuments = queries.Workspace.Stats.Files;
                    channel.Writer.TryWrite(last);
                    channel.Writer.TryComplete();
                }
#pragma warning disable CA1031 // Handed to the reader of the channel, which rethrows it.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    channel.Writer.TryComplete(ex);
                }
            },
            CancellationToken.None);

        await foreach (UsagesUpdate update in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            yield return update;
        }

        await work.ConfigureAwait(false);
    }

    public static async Task<SymbolSearchResults> SearchSymbolsAsync(SymbolSource source, SearchSymbolsRequest request, CancellationToken ct)
    {
        SymbolSearchResults reply = new();
        using Answer answer = await SideAsync(source, request.Side, ct).ConfigureAwait(false);
        if (answer.Queries is not { } queries)
        {
            reply.Status = answer.Status;
            reply.StatusMessage = answer.Message;
            return reply;
        }

        IReadOnlyList<SymbolPlace> results = await queries.SearchAsync(request.Query, request.Limit, ct).ConfigureAwait(false);
        reply.Status = SymbolStatus.Ready;
        reply.Results.AddRange(results.Select(r => Location(r, request.Side)));
        return reply;
    }

    public static async Task<MemberLenses> GetMemberLensesAsync(SymbolSource source, MemberLensesRequest request, CancellationToken ct)
    {
        MemberLenses reply = new();
        using Answer answer = await ResolveAsync(source, request.Path, request.Side, ct).ConfigureAwait(false);
        if (answer.Queries is not { } queries)
        {
            reply.Status = answer.Status;
            reply.StatusMessage = answer.Message;
            return reply;
        }

        if (SymbolQueries.IsWebFile(request.Path))
        {
            // Lenses are for C# members; a view, script or stylesheet has none (its usages come through FindUsages).
            reply.Status = await queries.HasWebFileAsync(request.Path, ct).ConfigureAwait(false) ? SymbolStatus.Ready : SymbolStatus.NotAvailable;
            reply.StatusMessage = reply.Status == SymbolStatus.Ready ? "" : NotInWorkspace(request.Path, request.Side);
            return reply;
        }

        if (!queries.Workspace.Contains(request.Path))
        {
            reply.Status = SymbolStatus.NotAvailable;
            reply.StatusMessage = NotInWorkspace(request.Path, request.Side);
            return reply;
        }

        IReadOnlyList<Lumen.Code.Symbols.MemberLens> lenses = await queries.LensesAsync(request.Path, ct).ConfigureAwait(false);
        reply.Status = SymbolStatus.Ready;
        reply.Lenses.AddRange(lenses.Select(l => new MemberLens
        {
            Name = l.Name,
            Kind = Kind(l.Kind),
            Line = l.Line,
            Column = l.Column,
            Length = l.Length,
            Detail = l.Display,
            References = l.References,
            OutsideChange = l.OutsideChange,
        }));
        return reply;
    }

    /// <summary>The SymbolsReady event for a finished build.</summary>
    public static SymbolsReady Ready(CodeWorkspace? workspace, string? problem, TimeSpan duration)
    {
        if (workspace is null)
        {
            return new SymbolsReady { Status = SymbolStatus.NotAvailable, Message = problem ?? "Symbols aren't available for this review.", DurationMs = (long)duration.TotalMilliseconds };
        }

        WorkspaceStats stats = workspace.Stats;
        SymbolsReady ready = new()
        {
            Status = SymbolStatus.Ready,
            Message = ReadyMessage(stats, duration),
            Projects = stats.Projects,
            Files = stats.Files,
            PackagesFound = stats.PackagesFound,
            PackagesMissing = stats.PackagesMissing,
            DurationMs = (long)duration.TotalMilliseconds,
        };
        ready.SkippedProjects.AddRange(workspace.Skipped.Select(s => $"{s.Path}: {s.Reason}"));
        ready.Notes.AddRange(workspace.Projects.SelectMany(p => p.Notes.Select(n => $"{(p.IsFallback ? CodeWorkspace.FallbackProjectName : p.File.Name)}: {n}")));
        ready.Notes.AddRange(workspace.Projects.Where(p => p.PackagesMissing.Count > 0)
            .Select(p => $"{p.File.Name}: {p.PackagesMissing.Count} package{(p.PackagesMissing.Count == 1 ? "" : "s")} not in the NuGet cache ({string.Join(", ", p.PackagesMissing.Take(5))}{(p.PackagesMissing.Count > 5 ? ", …" : "")})"));
        return ready;
    }

    public static string ReadyMessage(WorkspaceStats stats, TimeSpan duration) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Symbols ready: {stats.Files:N0} files in {stats.Projects} project{(stats.Projects == 1 ? "" : "s")}, {stats.PackagesFound:N0} packages found{(stats.PackagesMissing > 0 ? $", {stats.PackagesMissing:N0} missing" : "")} ({Describe(duration)}).");

    public static string Describe(TimeSpan span) => span.TotalMinutes >= 1
        ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{span.TotalMinutes:0.#} min")
        : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{span.TotalSeconds:0.#} s");

    /// <summary>
    /// The queries for a file the symbol service reads (C#, Razor, WebForms, scripts, TypeScript, stylesheets) on the side asked
    /// for, or the status that explains why there are none. The base side is built on the first request for it.
    /// </summary>
    private static async Task<Answer> ResolveAsync(SymbolSource source, string path, CodeSide side, CancellationToken ct)
    {
        if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !SymbolQueries.IsWebFile(path))
        {
            return new Answer(null, SymbolStatus.UnsupportedFile, UnsupportedFileMessage);
        }

        return await SideAsync(source, side, ct).ConfigureAwait(false);
    }

#pragma warning disable CA2000 // The answer owns the lease it carries, and every caller disposes the answer.
    private static async Task<Answer> SideAsync(SymbolSource source, CodeSide side, CancellationToken ct)
    {
        SymbolLease? head = await source.HeadAsync(ct).ConfigureAwait(false);
        if (head is null)
        {
            // The base side too: a review whose head can't be read has no base either, for the same reason.
            return new Answer(null, SymbolStatus.NotAvailable, source.Problem ?? "Symbols aren't available for this review.");
        }

        if (side != CodeSide.Base)
        {
            return new Answer(head, SymbolStatus.Ready, "");
        }

        head.Dispose();
        SymbolLease? @base = await source.BaseAsync(ct).ConfigureAwait(false);
        return @base is null
            ? new Answer(null, SymbolStatus.SideNotAvailable, source.BaseProblem ?? BaseSideMessage)
            : new Answer(@base, SymbolStatus.Ready, "");
    }
#pragma warning restore CA2000

    private static async Task<(SymbolStatus Status, string Message)> NoSymbolAsync(SymbolQueries queries, string path, CodeSide side, CancellationToken ct)
    {
        bool known = SymbolQueries.IsWebFile(path) ? await queries.HasWebFileAsync(path, ct).ConfigureAwait(false) : queries.Workspace.Contains(path);
        return known ? (SymbolStatus.NoSymbol, NoSymbolMessage) : (SymbolStatus.NotAvailable, NotInWorkspace(path, side));
    }

    private static string NotInWorkspace(string path, CodeSide side) => side == CodeSide.Base
        ? $"{System.IO.Path.GetFileName(path)} isn't in the base's code (it may be build output, generated, too large, or not at the merge-base)."
        : $"{System.IO.Path.GetFileName(path)} isn't in the head's code (it may be build output, generated, too large, or not at head).";

    public static SymbolLocation Location(SymbolPlace place, CodeSide side) => new()
    {
        Path = place.Path,
        Side = side,
        Line = place.Line,
        Column = place.Column,
        Length = place.Length,
        LineText = place.LineText,
        SymbolName = place.Name,
        SymbolKind = Kind(place.Kind),
        Container = place.Container,
        InChange = place.InChange,
        OnChangedLine = place.OnChangedLine,
    };

    private static SymbolUsage Usage(Usage usage, CodeSide side) => new()
    {
        Location = Location(usage.Place, side),
        Kind = usage.Kind switch
        {
            Lumen.Code.Symbols.UsageKind.Definition => UsageKind.Definition,
            Lumen.Code.Symbols.UsageKind.Implementation => UsageKind.Implementation,
            Lumen.Code.Symbols.UsageKind.Override => UsageKind.Override,
            Lumen.Code.Symbols.UsageKind.Derived => UsageKind.Derived,
            Lumen.Code.Symbols.UsageKind.Base => UsageKind.Base,
            Lumen.Code.Symbols.UsageKind.Call => UsageKind.Call,
            Lumen.Code.Symbols.UsageKind.Render => UsageKind.Render,
            Lumen.Code.Symbols.UsageKind.Request => UsageKind.Request,
            Lumen.Code.Symbols.UsageKind.ViewModel => UsageKind.ViewModel,
            Lumen.Code.Symbols.UsageKind.TagHelper => UsageKind.TagHelper,
            Lumen.Code.Symbols.UsageKind.Selector => UsageKind.Selector,
            Lumen.Code.Symbols.UsageKind.Load => UsageKind.Load,
            Lumen.Code.Symbols.UsageKind.Markup => UsageKind.Markup,
            _ => UsageKind.Reference,
        },
        Enclosing = usage.Enclosing,
        InMetadata = usage.InMetadata,
        Assembly = usage.Assembly,
    };

    /// <summary>The two enums list the same kinds in the same order.</summary>
    private static CodeSymbolKind Kind(Lumen.Code.Symbols.CodeSymbolKind kind) => (CodeSymbolKind)(int)kind;

    /// <summary>One side's queries, its workspace kept until the answer is written, or why there are none.</summary>
    private sealed record Answer(SymbolLease? Lease, SymbolStatus Status, string Message) : IDisposable
    {
        public SymbolQueries? Queries => Lease?.Queries;

        public void Dispose() => Lease?.Dispose();
    }

    /// <summary>Reports on the caller's thread, so updates keep their order (Progress&lt;T&gt; posts to the thread pool).</summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
