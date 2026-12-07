using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Lumen.Contracts;
using Lumen.Roslyn.Symbols;
using CodeFoldKind = Lumen.Contracts.CodeFoldKind;
using CodeSymbolKind = Lumen.Contracts.CodeSymbolKind;
using MemberLens = Lumen.Contracts.MemberLens;
using UsageKind = Lumen.Contracts.UsageKind;
using UsageSearch = Lumen.Contracts.UsageSearch;

namespace Lumen.Engine.Symbols;

/// <summary>
/// The symbol RPCs (docs/code-area.md, "Contract") over a <see cref="SymbolSource"/>: request in, reply out. Shared
/// by the gRPC service and by app tests that answer symbol calls from a real workspace over a directory.
/// </summary>
public static class SymbolRequests
{
    public const string UnsupportedFileMessage = "No symbols for this kind of file yet.";

    public const string BaseSideMessage = "Symbols for the base side aren't loaded yet; only head lines navigate.";

    public const string NoSymbolMessage = "Nothing to go to here.";

    public static async Task<FileSymbols> GetFileSymbolsAsync(SymbolSource source, FileSymbolsRequest request, CancellationToken ct)
    {
        var reply = new FileSymbols { Path = request.Path, Side = request.Side };
        var (queries, status, message) = await ResolveAsync(source, request.Path, request.Side, ct).ConfigureAwait(false);
        if (queries is null)
        {
            reply.Status = status;
            reply.StatusMessage = message;
            return reply;
        }

        var file = await queries.FileAsync(request.Path, ct).ConfigureAwait(false);
        if (file is null)
        {
            reply.Status = SymbolStatus.NotAvailable;
            reply.StatusMessage = NotInWorkspace(request.Path);
            return reply;
        }

        reply.Status = SymbolStatus.Ready;
        reply.Project = file.Project;
        reply.Classifications.AddRange(file.Classifications.Select(c =>
        {
            var span = new ClassifiedSpan { Line = c.Line, Column = c.Column, Length = c.Length, Classification = c.Classification };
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
        var reply = new SymbolDefinitions();
        var (queries, status, message) = await ResolveAsync(source, request.Path, request.Side, ct).ConfigureAwait(false);
        if (queries is null)
        {
            reply.Status = status;
            reply.StatusMessage = message;
            return reply;
        }

        var definitions = await queries.DefinitionAsync(request.Path, request.Line, request.Column, ct).ConfigureAwait(false);
        reply.Status = definitions.Count == 0 ? NoSymbol(queries, request.Path, out message) : SymbolStatus.Ready;
        reply.StatusMessage = definitions.Count == 0 ? message : "";
        reply.Definitions.AddRange(definitions.Select(d => new SymbolDefinition { Location = Location(d.Place, request.Side), InMetadata = d.InMetadata, Assembly = d.Assembly }));
        return reply;
    }

    public static async Task<SymbolHover> GetHoverAsync(SymbolSource source, SymbolAtRequest request, CancellationToken ct)
    {
        var reply = new SymbolHover();
        var (queries, status, message) = await ResolveAsync(source, request.Path, request.Side, ct).ConfigureAwait(false);
        if (queries is null)
        {
            reply.Status = status;
            reply.StatusMessage = message;
            return reply;
        }

        var hover = await queries.HoverAsync(request.Path, request.Line, request.Column, ct).ConfigureAwait(false);
        if (hover is null)
        {
            reply.Status = NoSymbol(queries, request.Path, out message);
            reply.StatusMessage = message;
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
        return reply;
    }

    /// <summary>
    /// The FindUsages stream: a header naming the symbol, batches as documents are searched, and a last message with
    /// done = true. Cancelling <paramref name="ct"/> (the client closing the call) stops the search.
    /// </summary>
    public static async IAsyncEnumerable<UsagesUpdate> FindUsagesAsync(SymbolSource source, FindUsagesRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        var (queries, status, message) = await ResolveAsync(source, request.Path, request.Side, ct).ConfigureAwait(false);
        if (queries is null)
        {
            yield return new UsagesUpdate { Status = status, StatusMessage = message, Done = true };
            yield break;
        }

        var symbols = await queries.SymbolsAtAsync(request.Path, request.Line, request.Column, ct).ConfigureAwait(false);
        if (symbols.Count == 0)
        {
            yield return new UsagesUpdate { Status = NoSymbol(queries, request.Path, out message), StatusMessage = message, Done = true };
            yield break;
        }

        yield return new UsagesUpdate
        {
            Status = SymbolStatus.Ready,
            Symbol = symbols[0].ToDisplayString(SymbolQueries.SignatureFormat),
            SymbolKind = Kind(SymbolQueries.KindOf(symbols[0])),
        };

        var channel = Channel.CreateUnbounded<UsagesUpdate>(new UnboundedChannelOptions { SingleReader = true });
        var progress = new SyncProgress<UsageProgress>(p =>
        {
            var update = new UsagesUpdate { Status = SymbolStatus.Ready, SearchedDocuments = p.Searched, TotalDocuments = p.Total };
            update.Usages.AddRange(p.Found.Select(u => Usage(u, request.Side)));
            channel.Writer.TryWrite(update);
        });
        var search = request.Search switch
        {
            UsageSearch.Implementations => Roslyn.Symbols.UsageSearch.Implementations,
            UsageSearch.Callers => Roslyn.Symbols.UsageSearch.Callers,
            UsageSearch.Bases => Roslyn.Symbols.UsageSearch.Bases,
            _ => Roslyn.Symbols.UsageSearch.References,
        };
        var work = Task.Run(
            async () =>
            {
                try
                {
                    var result = await queries.FindUsagesAsync(request.Path, request.Line, request.Column, search, progress, ct).ConfigureAwait(false);
                    var last = new UsagesUpdate { Status = SymbolStatus.Ready, Done = true };
                    last.FinalUsages.AddRange((result?.Usages ?? []).Select(u => Usage(u, request.Side)));
                    last.SearchedDocuments = last.TotalDocuments = queries.Workspace.Stats.Files;
                    channel.Writer.TryWrite(last);
                    channel.Writer.TryComplete();
                }
                catch (Exception ex)
                {
                    channel.Writer.TryComplete(ex);
                }
            },
            CancellationToken.None);

        await foreach (var update in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            yield return update;
        }

        await work.ConfigureAwait(false);
    }

    public static async Task<SymbolSearchResults> SearchSymbolsAsync(SymbolSource source, SearchSymbolsRequest request, CancellationToken ct)
    {
        var reply = new SymbolSearchResults();
        if (request.Side == CodeSide.Base)
        {
            reply.Status = SymbolStatus.SideNotAvailable;
            reply.StatusMessage = BaseSideMessage;
            return reply;
        }

        var queries = await source.HeadAsync(ct).ConfigureAwait(false);
        if (queries is null)
        {
            reply.Status = SymbolStatus.NotAvailable;
            reply.StatusMessage = source.Problem ?? "Symbols aren't available for this review.";
            return reply;
        }

        var results = await queries.SearchAsync(request.Query, request.Limit, ct).ConfigureAwait(false);
        reply.Status = SymbolStatus.Ready;
        reply.Results.AddRange(results.Select(r => Location(r, request.Side)));
        return reply;
    }

    public static async Task<MemberLenses> GetMemberLensesAsync(SymbolSource source, MemberLensesRequest request, CancellationToken ct)
    {
        var reply = new MemberLenses();
        var (queries, status, message) = await ResolveAsync(source, request.Path, request.Side, ct).ConfigureAwait(false);
        if (queries is null)
        {
            reply.Status = status;
            reply.StatusMessage = message;
            return reply;
        }

        if (!queries.Workspace.Contains(request.Path))
        {
            reply.Status = SymbolStatus.NotAvailable;
            reply.StatusMessage = NotInWorkspace(request.Path);
            return reply;
        }

        var lenses = await queries.LensesAsync(request.Path, ct).ConfigureAwait(false);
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

        var stats = workspace.Stats;
        var ready = new SymbolsReady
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

    // ---------------------------------------------------------------- helpers

    /// <summary>The queries for a C# file on the head side, or the status that explains why there are none.</summary>
    private static async Task<(SymbolQueries? Queries, SymbolStatus Status, string Message)> ResolveAsync(SymbolSource source, string path, CodeSide side, CancellationToken ct)
    {
        if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            return (null, SymbolStatus.UnsupportedFile, UnsupportedFileMessage);
        }

        if (side == CodeSide.Base)
        {
            return (null, SymbolStatus.SideNotAvailable, BaseSideMessage);
        }

        var queries = await source.HeadAsync(ct).ConfigureAwait(false);
        return queries is null
            ? (null, SymbolStatus.NotAvailable, source.Problem ?? "Symbols aren't available for this review.")
            : (queries, SymbolStatus.Ready, "");
    }

    private static SymbolStatus NoSymbol(SymbolQueries queries, string path, out string message)
    {
        if (!queries.Workspace.Contains(path))
        {
            message = NotInWorkspace(path);
            return SymbolStatus.NotAvailable;
        }

        message = NoSymbolMessage;
        return SymbolStatus.NoSymbol;
    }

    private static string NotInWorkspace(string path) =>
        $"{System.IO.Path.GetFileName(path)} isn't in the head's code (it may be build output, generated, too large, or not at head).";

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
            Roslyn.Symbols.UsageKind.Definition => UsageKind.Definition,
            Roslyn.Symbols.UsageKind.Implementation => UsageKind.Implementation,
            Roslyn.Symbols.UsageKind.Override => UsageKind.Override,
            Roslyn.Symbols.UsageKind.Derived => UsageKind.Derived,
            Roslyn.Symbols.UsageKind.Base => UsageKind.Base,
            Roslyn.Symbols.UsageKind.Call => UsageKind.Call,
            _ => UsageKind.Reference,
        },
        Enclosing = usage.Enclosing,
        InMetadata = usage.InMetadata,
        Assembly = usage.Assembly,
    };

    /// <summary>The two enums list the same kinds in the same order.</summary>
    private static CodeSymbolKind Kind(Roslyn.Symbols.CodeSymbolKind kind) => (CodeSymbolKind)(int)kind;

    /// <summary>Reports on the caller's thread, so updates keep their order (Progress&lt;T&gt; posts to the thread pool).</summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
