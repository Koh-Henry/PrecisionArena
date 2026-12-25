using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Org.BouncyCastle.Tls;
using PrecisionArena.ClientCore;
using PrecisionArena.ClientCore.Channel;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.Server;
using Steamworks;

// R1 NativeAOT spike, second half: do the libraries the game gained in Phase 2 work when compiled ahead of time?
// Runs the round channel's real DTLS handshake (BouncyCastle) in memory, the Steamworks.NET marshalling the login uses,
// and the ranked message codec. It never starts Steam and needs no Valve files. Exits with the number of failed checks.
TimeSpan patience = TimeSpan.FromSeconds(20);
int failures = 0;
Console.WriteLine($"runtime={Environment.Version}, dynamicCode={RuntimeFeature.IsDynamicCodeSupported}");

await Check("BouncyCastle: pinned DTLS 1.2 handshake, one record each way", async () =>
{
    using var certificate = TestCertificates.CreateServer();
    var (client, server) = await Handshake(CertificatePin.Compute(certificate), certificate).WaitAsync(patience);
    string up = Exchange(client, server, "shot");
    string down = Exchange(server, client, "verdict");
    return up == "shot" && down == "verdict" ? "both records arrived" : throw new InvalidOperationException($"got '{up}' and '{down}'");
});

await Check("BouncyCastle: a wrong pin is refused", async () =>
{
    using var certificate = TestCertificates.CreateServer();
    using var other = TestCertificates.CreateServer();
    try
    {
        await Handshake(CertificatePin.Compute(other), certificate).WaitAsync(patience);
    }
    catch (ChannelPinMismatchException)
    {
        return "ChannelPinMismatchException";
    }

    throw new InvalidOperationException("the handshake was accepted");
});

await Check("Steamworks.NET: callback struct and its identity attribute", () =>
{
    // What Callback<T> does with each native message: read the ID from an attribute, then copy the struct out of native memory.
    int size = Marshal.SizeOf<GetAuthSessionTicketResponse_t>();
    nint memory = Marshal.AllocHGlobal(size);
    try
    {
        Marshal.WriteInt32(memory, 0, 77);
        Marshal.WriteInt32(memory, 4, (int)EResult.k_EResultOK);
        var response = (GetAuthSessionTicketResponse_t)Marshal.PtrToStructure(memory, typeof(GetAuthSessionTicketResponse_t))!;
        int attributes = typeof(GetAuthSessionTicketResponse_t).GetCustomAttributes(inherit: false).Length;
        return Task.FromResult(response.m_hAuthTicket.m_HAuthTicket == 77 && response.m_eResult == EResult.k_EResultOK && attributes > 0
            ? $"{size} bytes, {attributes} attribute(s)"
            : throw new InvalidOperationException($"ticket {response.m_hAuthTicket.m_HAuthTicket}, result {response.m_eResult}, attributes {attributes}"));
    }
    finally
    {
        Marshal.FreeHGlobal(memory);
    }
});

await Check("Steamworks.NET: a native call reaches the loader without Valve's DLL", () =>
{
    try
    {
        SteamAPI.InitEx(out string _);
    }
    catch (Exception e) when (e.GetBaseException() is DllNotFoundException)
    {
        return Task.FromResult("DllNotFoundException, as the game expects");
    }

    throw new InvalidOperationException("no DllNotFoundException: remove steam_api64.dll from the output");
});

await Check("Ranked messages: codec round trip", () =>
{
    var shot = new ShotMessage { RoundId = 42, Sequence = 1, TargetId = 2, TargetTick = 3, X = PayloadLimits.MinX, Y = PayloadLimits.MinY };
    var decoded = RankedCodec.DecodeClient(RankedCodec.Encode(shot));
    return Task.FromResult(shot.Equals(decoded.Message) ? "equal" : throw new InvalidOperationException(decoded.Error ?? "not equal"));
});

Console.WriteLine($"{failures} failed");
return failures;

async Task Check(string name, Func<Task<string>> run)
{
    try
    {
        Console.WriteLine($"PASS {name}: {await run()}");
    }
    catch (Exception e)
    {
        failures++;
        Exception cause = e.GetBaseException();
        Console.WriteLine($"FAIL {name}: {cause.GetType().Name}: {cause.Message}");
    }
}

static async Task<(DtlsTransport Client, DtlsTransport Server)> Handshake(string pin, System.Security.Cryptography.X509Certificates.X509Certificate2 certificate)
{
    var (clientEnd, serverEnd) = DatagramPipe.Create();
    Task<DtlsTransport> server = Task.Run(() => ChannelDtlsServer.Accept(ChannelCredentials.FromCertificate(certificate), serverEnd, null));
    DtlsTransport client = await Task.Run(() => ChannelDtlsClient.Connect(clientEnd, pin));
    return (client, await server);
}

static string Exchange(DtlsTransport from, DtlsTransport to, string text)
{
    byte[] sent = Encoding.UTF8.GetBytes(text);
    from.Send(sent, 0, sent.Length);
    var buffer = new byte[2000];
    var deadline = Stopwatch.StartNew();
    while (deadline.Elapsed < TimeSpan.FromSeconds(5))
    {
        int count = to.Receive(buffer, 0, buffer.Length, 100);
        if (count >= 0)
        {
            return Encoding.UTF8.GetString(buffer, 0, count);
        }
    }

    throw new TimeoutException("no record arrived");
}
