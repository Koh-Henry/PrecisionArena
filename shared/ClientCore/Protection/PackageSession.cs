using System;
using System.Threading;
using System.Threading.Tasks;

namespace PrecisionArena.ClientCore;

/// <summary>One background inspection per launch. A blocked OS read cannot hold the game or publish late.</summary>
public sealed class PackageSession(Func<CancellationToken, Task<ProtectionStatus>> inspect, TimeSpan timeout) : IProtectionSession
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _gate = new();
    private volatile ProtectionStatus _status = new(ProtectionState.Initializing, "signed", null);
    private bool _disposed;
    private bool _started;

    public PackageSession(string root, PackageTrust trust)
        : this(token => Task.FromResult(PackageInspection.Check(root, trust, token)), TimeSpan.FromSeconds(10)) { }

    public ProtectionStatus Status => _status;
    public Task Completion { get; private set; } = Task.CompletedTask;

    public void Initialize()
    {
        lock (_gate)
        {
            if (_disposed || _started) return;
            _started = true;
            Completion = RunAsync(_lifetime.Token);
        }
    }

    private async Task RunAsync(CancellationToken token)
    {
        ProtectionStatus result;
        using var work = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            var stop = work.Token;
            result = await Task.Run(() => inspect(stop)).WaitAsync(timeout, token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            work.Cancel();
            result = new(ProtectionState.Failed, "signed", e is TimeoutException ? "timeout" : "unavailable");
        }
        lock (_gate)
        {
            if (!_disposed) _status = result;
        }
    }

    public void BeginRound(long roundId) { }
    public void EndRound(long roundId) { }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
