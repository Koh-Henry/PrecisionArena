using System;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Server;

namespace PrecisionArena.Ranked.TestSupport;

/// <summary>Hold the first save on the writer's thread, leaving all other operations available.</summary>
public sealed class GatedRoundStore(IRoundStore inner) : IRoundStore
{
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _submissions;

    public Task Entered => _entered.Task;
    public int Submissions => Volatile.Read(ref _submissions);
    public void Release() => _release.TrySetResult();

    public SaveReceipt Save(RankedRoundRecord record, DateTimeOffset finishedUtc)
    {
        if (Interlocked.Increment(ref _submissions) == 1)
        {
            _entered.SetResult();
            _release.Task.GetAwaiter().GetResult();
        }

        return inner.Save(record, finishedUtc);
    }

    public Admission CheckIn(ulong steamId, DateTimeOffset now) => inner.CheckIn(steamId, now);
    public BoardSnapshot ReadBoard(ulong caller, ulong[]? friendIds) => inner.ReadBoard(caller, friendIds);
    public void Probe() => inner.Probe();
}
