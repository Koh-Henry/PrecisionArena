using System;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>
/// One round's shot timing: callback → decision (outcome handled in the pump), decision → the next render submission
/// (<c>FramePostDraw</c>, not photons), callback → render submission, and presented lag (accepted tick − presented tick,
/// hit and miss only). Holds at most <see cref="Capacity"/> pending shots, like the shot queue; overflow is counted.
/// </summary>
public sealed class ShotTimingTracker
{
    public const int Capacity = 256;
    private readonly Pending[] _pending = new Pending[Capacity];
    private int _count;

    public int Submitted { get; private set; }

    public int Resolved { get; private set; }

    /// <summary>Outcomes with status <c>rejected</c>, for any adapter or simulation reason; excluded from presented lag.</summary>
    public int Rejected { get; private set; }

    public int PendingOverflow { get; private set; }

    /// <summary>Submitted shots with no outcome yet. Must be 0 when a round ends.</summary>
    public int Unresolved
    {
        get
        {
            int n = 0;
            for (int i = 0; i < _count; i++)
            {
                n += _pending[i].DecisionUs is null ? 1 : 0;
            }

            return n;
        }
    }

    /// <summary>Decided shots still waiting for a render submission.</summary>
    public int AwaitingPostDraw => _count - Unresolved;

    public LatencyHistogram CallbackToDecision { get; } = new();

    public LatencyHistogram DecisionToPostDraw { get; } = new();

    public LatencyHistogram CallbackToPostDraw { get; } = new();

    /// <summary>In ticks, not microseconds.</summary>
    public LatencyHistogram PresentedLag { get; } = new();

    public void Reset()
    {
        _count = 0;
        Submitted = 0;
        Resolved = 0;
        Rejected = 0;
        PendingOverflow = 0;
        CallbackToDecision.Clear();
        DecisionToPostDraw.Clear();
        CallbackToPostDraw.Clear();
        PresentedLag.Clear();
    }

    /// <summary>From the input router, right after <c>SubmitShot</c>.</summary>
    public void OnSubmitted(int sequence, long callbackUs, int presentedTick)
    {
        Submitted++;
        if (_count == Capacity)
        {
            PendingOverflow++;
            return;
        }

        _pending[_count++] = new Pending(sequence, callbackUs, presentedTick, null);
    }

    /// <summary>From the screen's <c>ShotResolved</c> handler, inside the pump.</summary>
    public void OnResolved(ShotOutcomeDto outcome, long nowUs)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        for (int i = 0; i < _count; i++)
        {
            ref Pending p = ref _pending[i];
            if (p.Sequence != outcome.Sequence || p.DecisionUs is not null)
            {
                continue;
            }

            Resolved++;
            p.DecisionUs = nowUs;
            CallbackToDecision.Add(nowUs - p.CallbackUs);
            if (outcome.Status == ShotStatuses.Rejected)
            {
                Rejected++;
            }
            else
            {
                PresentedLag.Add(outcome.AcceptedTick - p.PresentedTick);
            }

            return;
        }
    }

    /// <summary>From <c>RenderingServer.FramePostDraw</c>: closes every decided shot.</summary>
    public void OnPostDraw(long nowUs)
    {
        int kept = 0;
        for (int i = 0; i < _count; i++)
        {
            Pending p = _pending[i];
            if (p.DecisionUs is { } decided)
            {
                DecisionToPostDraw.Add(nowUs - decided);
                CallbackToPostDraw.Add(nowUs - p.CallbackUs);
            }
            else
            {
                _pending[kept++] = p;
            }
        }

        _count = kept;
    }

    private struct Pending(int sequence, long callbackUs, int presentedTick, long? decisionUs)
    {
        public int Sequence = sequence;
        public long CallbackUs = callbackUs;
        public int PresentedTick = presentedTick;
        public long? DecisionUs = decisionUs;
    }
}
