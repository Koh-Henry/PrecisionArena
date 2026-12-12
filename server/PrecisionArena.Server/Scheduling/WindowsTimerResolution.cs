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

    // processthreadsapi.h: PROCESS_INFORMATION_CLASS.ProcessPowerThrottling, PROCESS_POWER_THROTTLING_CURRENT_VERSION
    // and PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION.
    private const int ProcessPowerThrottling = 4;
    private const uint ProcessPowerThrottlingCurrentVersion = 1;
    private const uint ProcessPowerThrottlingIgnoreTimerResolution = 0x4;

    // PROCESS_POWER_THROTTLING_STATE
    private struct ProcessPowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    /// <summary>True when the resolution was raised, and <see cref="Restore"/> must be called.</summary>
    public static bool TryRaise() => OperatingSystem.IsWindows() && TimeBeginPeriod(PeriodMs) == NoError;

    /// <summary>
    /// Opts the process out of Windows' timer throttling (Windows 11), under which a process with no visible window can
    /// have its timer resolution request ignored and sleep up to ~16 ms again. False off Windows, or where the flag isn't
    /// supported; it never throws.
    /// </summary>
    public static bool TryIgnoreThrottling()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            var state = new ProcessPowerThrottlingState
            {
                Version = ProcessPowerThrottlingCurrentVersion,
                ControlMask = ProcessPowerThrottlingIgnoreTimerResolution,
                StateMask = 0,
            };
            return SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf<ProcessPowerThrottlingState>());
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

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

    [SupportedOSPlatform("windows")]
    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetCurrentProcess();

    [SupportedOSPlatform("windows")]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessInformation(IntPtr process, int informationClass, ref ProcessPowerThrottlingState information, uint size);
}
