using System;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

public interface IRankedTransport : IDisposable
{
    /// <summary>Raised on the network task with the receipt time from the session clock.</summary>
    event Action<RankedServerMessage, long>? Received;

    /// <summary>Raised once, with the reason, when the connection ends.</summary>
    event Action<string>? Closed;

    Task ConnectAsync(RankedServerEndpoint endpoint, CancellationToken cancellationToken);

    Task SendAsync(RankedClientMessage message, CancellationToken cancellationToken);
}
