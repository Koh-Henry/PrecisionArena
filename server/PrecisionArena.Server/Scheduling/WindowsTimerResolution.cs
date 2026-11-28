using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PrecisionArena.Server;

/// <summary>
/// Windows' default timer resolution is 15.6 ms, so Thread.Sleep(1) would sleep about 16 ms and send target
/// changes late. The scheduler raises it to 1 ms while it runs. Other platforms already sleep about 1 ms.
/// </summary>
internal static partial class WindowsTimerResolution
{
    private const uint PeriodMs = 1;
    private const uint NoError = 0;

    /// <summary>True when the resolution was raised, and <see cref="Restore"/> must be called.</summary>
    public static bool TryRaise() => OperatingSystem.IsWindows() && TimeBeginPeriod(PeriodMs) == NoError;

    public static void Restore()
    {
        if (OperatingSystem.IsWindows())
        {
            TimeEndPeriod(PeriodMs);
        }
    }

    [SupportedOSPlatform("windows")]
    [LibraryImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static partial uint TimeBeginPeriod(uint periodMs);

    [SupportedOSPlatform("windows")]
    [LibraryImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static partial uint TimeEndPeriod(uint periodMs);
}
