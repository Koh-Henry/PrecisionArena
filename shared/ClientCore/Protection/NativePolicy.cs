using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace PrecisionArena.ClientCore;

internal static partial class NativePolicy
{
    // Erased by the compiler outside the internal headless comparison copies.
    static partial void Review(Recommend recommend);

    private static readonly object Gate = new();

    [StructLayout(LayoutKind.Sequential)]
    private struct Result
    {
        public RepairGroup Group;
        public Observation Reason;
        public RepairAction Action;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint Version();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Recommend(uint abi, Observation core, Observation ranked, Observation protection, out Result result, uint size);

    public static RepairRecommendation? Evaluate(string path, Observation core, Observation ranked, out Observation health)
    {
        health = Observation.Unreadable;
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64 || !Monitor.TryEnter(Gate))
            return null;
        try
        {
            const uint searchSystem32 = 0x800;
            string redirect = Environment.ProcessPath + ".local";
            if (GetModuleHandleW(PackageManifest.Policy) != 0 || File.Exists(redirect) || Directory.Exists(redirect))
                return null;
            nint module = LoadLibraryExW(path, 0, searchSystem32);
            if (module == 0) return null;
            try
            {
                if (!NativeLibrary.TryGetExport(module, "pa_policy_version", out var version)) return null;
                if (Marshal.GetDelegateForFunctionPointer<Version>(version)() != 1)
                {
                    health = Observation.WrongVersion;
                    return null;
                }
                if (!NativeLibrary.TryGetExport(module, "pa_recommend", out var entry)) return null;
                var recommend = Marshal.GetDelegateForFunctionPointer<Recommend>(entry);
                if (recommend(1, core, ranked, Observation.Match, out var result, 12) != 0 ||
                    result.Group > RepairGroup.Protection || result.Reason > Observation.Missing ||
                    result.Action > RepairAction.ExtractMatchingPackage) return null;
                health = Observation.Match;
                Review(recommend);
                return new(result.Group, result.Reason, result.Action);
            }
            finally { NativeLibrary.Free(module); }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            health = Observation.Unreadable;
            return null;
        }
        finally { Monitor.Exit(Gate); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint LoadLibraryExW(string path, nint file, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint GetModuleHandleW(string name);
}
