using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Research.NativeBridge;

/// <summary>Source-generated P/Invoke (AOT-friendly). The resolver maps "pa_bridge" to whichever DLL the spike loaded.</summary>
internal static partial class PaBridge
{
    public const string Library = "pa_bridge";

    [LibraryImport(Library, EntryPoint = "pa_bridge_abi_version")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static partial uint AbiVersion();

    [LibraryImport(Library, EntryPoint = "pa_bridge_checksum")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static unsafe partial int Checksum(byte* data, int length, uint* result);

    internal static unsafe int Checksum(ReadOnlySpan<byte> data, int length, out uint result)
    {
        uint value = 0;
        fixed (byte* p = data)
        {
            int code = Checksum(p, length, &value);
            result = value;
            return code;
        }
    }
}

/// <summary>Spike-only <see cref="IProtectionSession"/>: proves the seam can carry a native component. Never shipped.</summary>
internal sealed class NativeProbeSession : IProtectionSession
{
    public const string Provider = "native-bridge";
    private readonly string _dllPath;
    private nint _handle;

    public NativeProbeSession(string dllPath) => _dllPath = dllPath;

    public ProtectionStatus Status { get; private set; } = new(ProtectionState.Initializing, Provider, null);

    public void Initialize()
    {
        if (!NativeLibrary.TryLoad(_dllPath, out _handle))
        {
            // A present file that will not load usually lacks a dependency, such as the VC++ runtime for a /MD build.
            Status = new ProtectionStatus(ProtectionState.Failed, Provider, System.IO.File.Exists(_dllPath) ? "load failed" : "missing");
            return;
        }

        NativeLibrary.SetDllImportResolver(Assembly.GetExecutingAssembly(), (name, _, _) => name == PaBridge.Library ? _handle : 0);
        uint version = PaBridge.AbiVersion();
        Status = version == 1
            ? new ProtectionStatus(ProtectionState.Active, Provider, "abi 1")
            : new ProtectionStatus(ProtectionState.Failed, Provider, "abi mismatch");
    }

    public void BeginRound(long roundId)
    {
        if (Status.State != ProtectionState.Active)
        {
            return;
        }

        Span<byte> id = stackalloc byte[8];
        BitConverter.TryWriteBytes(id, roundId);
        if (PaBridge.Checksum(id, id.Length, out _) != 0)
        {
            Status = new ProtectionStatus(ProtectionState.Degraded, Provider, "checksum failed");
        }
    }

    public void EndRound(long roundId)
    {
    }

    public void Dispose()
    {
        if (_handle != 0)
        {
            NativeLibrary.Free(_handle);
            _handle = 0;
        }
    }
}
