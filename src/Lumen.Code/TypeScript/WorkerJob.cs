using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Lumen.Code.TypeScript;

/// <summary>
/// A Windows job object for one parse worker: Windows itself holds the worker to its memory, keeps it from starting other
/// programs, and ends it when the engine goes, however the engine goes.
/// </summary>
internal sealed partial class WorkerJob : IDisposable
{
    private const uint LimitActiveProcess = 0x8;
    private const uint LimitProcessMemory = 0x100;
    private const uint LimitDieOnUnhandledException = 0x400;
    private const uint LimitKillOnClose = 0x2000;
    private const int ExtendedLimitInformation = 9;

    private readonly SafeFileHandle _job;

    public WorkerJob(Process process, long maxBytes)
    {
        _job = CreateJobObject(0, null);
        ExtendedLimits limits = new()
        {
            Flags = LimitActiveProcess | LimitProcessMemory | LimitDieOnUnhandledException | LimitKillOnClose,
            ActiveProcessLimit = 1,
            ProcessMemoryLimit = (nuint)maxBytes,
        };
        if (_job.IsInvalid
            || !SetInformationJobObject(_job, ExtendedLimitInformation, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>())
            || !AssignProcessToJobObject(_job, process.SafeHandle))
        {
            Win32Exception error = new(Marshal.GetLastPInvokeError());
            _job.Dispose();
            throw error;
        }
    }

    public void Dispose() => _job.Dispose();

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial SafeFileHandle CreateJobObject(nint attributes, string? name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(SafeFileHandle job, int kind, ref ExtendedLimits limits, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    /// <summary>JOBOBJECT_EXTENDED_LIMIT_INFORMATION, with its nested structures laid flat (64-bit).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint Flags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }
}
