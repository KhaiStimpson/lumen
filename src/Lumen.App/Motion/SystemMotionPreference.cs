using System.Runtime.InteropServices;

namespace Lumen.App.Motion;

/// <summary>Reads the OS "show animations" preference.</summary>
public static partial class SystemMotionPreference
{
    private const uint SpiGetClientAreaAnimation = 0x1042;

    public static bool PrefersReducedMotion()
    {
        // LUMEN_REDUCED_MOTION is the deprecated name, still read so existing setups keep working.
        if ((Environment.GetEnvironmentVariable("SAGARO_REDUCED_MOTION") ?? Environment.GetEnvironmentVariable("LUMEN_REDUCED_MOTION")) is { Length: > 0 } flag)
        {
            return flag is "1" or "true";
        }

        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            return SystemParametersInfo(SpiGetClientAreaAnimation, 0, out bool enabled, 0) && !enabled;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint param, [MarshalAs(UnmanagedType.Bool)] out bool value, uint winIni);
}
