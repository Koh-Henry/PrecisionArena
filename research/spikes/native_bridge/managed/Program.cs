using System;
using System.Text;
using PrecisionArena.ClientCore;
using PrecisionArena.Research.NativeBridge;

// Usage: NativeBridgeHarness <path to pa_bridge.dll>. Prints one line per check. Exits 0 when the DLL loads and every
// check passes, 3 when it fails cleanly (missing, load failed, ABI mismatch), 1 on a wrong result. Never crashes.
if (args.Length != 1)
{
    Console.Error.WriteLine("usage: NativeBridgeHarness <pa_bridge.dll>");
    return 2;
}

using var session = new NativeProbeSession(args[0]);
session.Initialize();
Console.WriteLine(session.Status.ToLogLine());
if (session.Status.State != ProtectionState.Active)
{
    return session.Status.Detail is "missing" or "load failed" or "abi mismatch" ? 3 : 1;
}

int failures = 0;
void Expect(string what, int code, int expectedCode, uint value = 0, uint? expected = null)
{
    bool ok = code == expectedCode && (expected is null || value == expected);
    failures += ok ? 0 : 1;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}: code {code}{(expected is null ? string.Empty : $", 0x{value:x8}")}");
}

byte[] vector = Encoding.ASCII.GetBytes("123456789");
Expect("FNV-1a of \"123456789\"", PaBridge.Checksum(vector, vector.Length, out uint h1), 0, h1, 0xbb86b11cu);
Expect("FNV-1a of empty input", PaBridge.Checksum(ReadOnlySpan<byte>.Empty, 0, out uint h2), 0, h2, 0x811c9dc5u);
Expect("null data with length 5", PaBridge.Checksum(ReadOnlySpan<byte>.Empty, 5, out _), -1);
Expect("negative length", PaBridge.Checksum(vector, -1, out _), -2);
session.BeginRound(42);
Console.WriteLine(session.Status.ToLogLine());
return failures == 0 && session.Status.State == ProtectionState.Active ? 0 : 1;
