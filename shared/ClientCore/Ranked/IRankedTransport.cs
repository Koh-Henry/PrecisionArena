using System;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

public enum RankedTransportFailure
{
    None,
    PinMismatch,
}

public interface IRankedTransport : IDisposable
{
    /// <summary>Raised on the network task with the receipt time from the session clock.</summary>
    event Action<RankedServerMessage, long>? Received;

    /// <summary>Raised once, with the reason, when the connection ends.</summary>
    event Action<string>? Closed;

    /// <summary>Set before Closed for a failure that needs specific player advice. The reason is diagnostic only.</summary>
    RankedTransportFailure Failure => RankedTransportFailure.None;

    Task ConnectAsync(RankedServerEndpoint endpoint, CancellationToken cancellationToken);

    Task SendAsync(RankedClientMessage message, CancellationToken cancellationToken);
}
