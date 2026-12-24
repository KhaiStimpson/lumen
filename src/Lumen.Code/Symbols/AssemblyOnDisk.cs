using System.Collections.Concurrent;
using System.Reflection.PortableExecutable;
using Microsoft.CodeAnalysis;

namespace Lumen.Code.Symbols;

/// <summary>
/// An assembly a project references by path, read when a compilation first asks for it: a repository names thousands
/// and a review looks through a few projects. Only its metadata is read, never its code or resources, and the file isn't
/// kept open.
/// </summary>
internal sealed class AssemblyOnDisk : PortableExecutableReference
{
    // Weak, so what a closed review read goes with it. Workspaces open at the same time share one reference per file.
    private static readonly ConcurrentDictionary<string, WeakReference<AssemblyOnDisk>> Cache = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _path;
    private readonly Lazy<Metadata> _metadata;

    private AssemblyOnDisk(string path, MetadataReferenceProperties properties, Lazy<Metadata> metadata)
        : base(properties, path)
    {
        _path = path;
        _metadata = metadata;
    }

    public static AssemblyOnDisk At(string path)
    {
        while (true)
        {
            WeakReference<AssemblyOnDisk> held = Cache.GetOrAdd(path, p => new WeakReference<AssemblyOnDisk>(Create(p)));
            if (held.TryGetTarget(out AssemblyOnDisk? reference))
            {
                return reference;
            }

            Cache.TryUpdate(path, new WeakReference<AssemblyOnDisk>(Create(path)), held);
        }
    }

    private static AssemblyOnDisk Create(string path) => new(path, MetadataReferenceProperties.Assembly, new Lazy<Metadata>(() => Read(path)));

    protected override DocumentationProvider CreateDocumentationProvider()
    {
        string xml = Path.ChangeExtension(_path, ".xml");
        return File.Exists(xml) ? new DocumentationOnDisk(xml) : DocumentationProvider.Default;
    }

    // Roslyn reports an IOException or a BadImageFormatException from here as a reference it couldn't read.
    protected override Metadata GetMetadataImpl() => _metadata.Value;

    protected override PortableExecutableReference WithPropertiesImpl(MetadataReferenceProperties properties) => new AssemblyOnDisk(_path, properties, _metadata);

    private static AssemblyMetadata Read(string path)
    {
        ModuleMetadata? module = null;
        try
        {
            module = ModuleMetadata.CreateFromStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read), PEStreamOptions.PrefetchMetadata);

            // An assembly in several files: Roslyn finds the others beside it.
            if (!module.GetModuleNames().IsEmpty)
            {
                return AssemblyMetadata.CreateFromFile(path);
            }

            AssemblyMetadata assembly = AssemblyMetadata.Create(module);
            module = null;
            return assembly;
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException(ex.Message, ex);
        }
        finally
        {
            module?.Dispose();
        }
    }
}
