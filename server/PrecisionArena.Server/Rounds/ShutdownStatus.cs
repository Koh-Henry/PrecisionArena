using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace PrecisionArena.Server;

/// <summary>Capture this instance before RunAsync. Its snapshot survives host disposal and late writer completions.</summary>
public sealed class ShutdownStatus
{
    private readonly ConcurrentQueue<Task> _deliveries = new();

    public bool Failed { get; internal set; }

    public long[] UnfinishedIds { get; internal set; } = [];

    // EndDrain synchronously registers every outstanding close before the host takes its snapshot.
    internal void TrackDelivery(Task posting) => _deliveries.Enqueue(posting);

    internal Task WhenDeliveredAsync(CancellationToken limit) => Task.WhenAll(_deliveries).WaitAsync(limit);
}
