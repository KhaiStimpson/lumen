using System.Runtime;

namespace Lumen.Engine.Hosting;

/// <summary>What the engine has allocated, and the one place that asks the garbage collector to run.</summary>
public class ManagedHeap
{
    /// <summary>Bytes allocated since the engine started, collected or not.</summary>
    public virtual long AllocatedBytes => GC.GetTotalAllocatedBytes();

    /// <summary>Collects and compacts everything and returns the freed space to the system, which only this mode does.</summary>
    public virtual void Collect()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }
}
