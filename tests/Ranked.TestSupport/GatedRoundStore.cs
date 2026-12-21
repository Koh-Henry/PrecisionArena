using System;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Server;

namespace PrecisionArena.Ranked.TestSupport;

public enum GatedOperation { Save, CheckIn, ReadBoard }

/// <summary>Hold one call on its worker, leaving all other operations available.</summary>
public sealed class GatedRoundStore(IRoundStore inner, GatedOperation operation = GatedOperation.Save) : IRoundStore
{
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _submissions;
    private int _checkIns;
    private int _reads;

    public Task Entered => _entered.Task;
    public int Submissions => Volatile.Read(ref _submissions);
    public int CheckIns => Volatile.Read(ref _checkIns);
    public int Reads => Volatile.Read(ref _reads);
    public void Release() => _release.TrySetResult();

    private void CountAndHoldFirst(GatedOperation call, ref int count)
    {
        if (Interlocked.Increment(ref count) == 1 && call == operation)
        {
            _entered.SetResult();
            _release.Task.GetAwaiter().GetResult();
        }
    }

    public SaveReceipt Save(RankedRoundRecord record, DateTimeOffset finishedUtc)
    {
        CountAndHoldFirst(GatedOperation.Save, ref _submissions);
        return inner.Save(record, finishedUtc);
    }

    public Admission CheckIn(ulong steamId, DateTimeOffset now)
    {
        CountAndHoldFirst(GatedOperation.CheckIn, ref _checkIns);
        return inner.CheckIn(steamId, now);
    }

    public BoardSnapshot ReadBoard(ulong caller, ulong[]? friendIds)
    {
        CountAndHoldFirst(GatedOperation.ReadBoard, ref _reads);
        return inner.ReadBoard(caller, friendIds);
    }

    public void Probe() => inner.Probe();
}
