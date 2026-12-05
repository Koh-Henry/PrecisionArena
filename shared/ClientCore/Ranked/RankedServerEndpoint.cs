using System;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>Where the ranked server is and which public key it must present.</summary>
public sealed record RankedServerEndpoint(string Host, int Port, string CertificatePin)
{
    public Uri Uri => new($"wss://{Host}:{Port}{RankedProtocol.Path}");
}
