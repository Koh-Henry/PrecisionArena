using System;
using System.Collections.Generic;
using System.Diagnostics;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>Frame interval and process time while a round runs, plus stalls over 50 ms and 250 ms.</summary>
public sealed class FrameStats
{
    public const long StallUs = 50_000;
    public const long LongStallUs = 250_000;
    private long _lastFrameUs = long.MinValue;

    public LatencyHistogram IntervalUs { get; } = new();

    public LatencyHistogram ProcessUs { get; } = new();

    public long Stalls { get; private set; }

    public long LongStalls { get; private set; }

    public void Reset()
    {
        _lastFrameUs = long.MinValue;
        IntervalUs.Clear();
        ProcessUs.Clear();
        Stalls = 0;
        LongStalls = 0;
    }

    public void OnFrame(long nowUs, long processUs)
    {
        if (_lastFrameUs != long.MinValue)
        {
            long interval = nowUs - _lastFrameUs;
            IntervalUs.Add(interval);
            Stalls += interval > StallUs ? 1 : 0;
            LongStalls += interval > LongStallUs ? 1 : 0;
        }

        _lastFrameUs = nowUs;
        ProcessUs.Add(processUs);
    }
}

/// <summary>Pump duration and the ticks each pump advanced (0..32, then overflow).</summary>
public sealed class PumpStats
{
    public const int MaxTrackedTicks = 32;
    private readonly long[] _ticks = new long[MaxTrackedTicks + 2];

    public LatencyHistogram DurationUs { get; } = new();

    public int MaxTicks { get; private set; }

    public IReadOnlyList<long> TicksPerPump => _ticks;

    public void Reset()
    {
        Array.Clear(_ticks);
        DurationUs.Clear();
        MaxTicks = 0;
    }

    public void OnPump(long durationUs, int ticksAdvanced)
    {
        DurationUs.Add(durationUs);
        int ticks = Math.Max(ticksAdvanced, 0);
        _ticks[Math.Min(ticks, MaxTrackedTicks + 1)]++;
        MaxTicks = Math.Max(MaxTicks, ticks);
    }
}

/// <summary>
/// Opt-in diagnostics. Frames, input and memory cover the first running snapshot through the terminal snapshot.
/// A round that ends before first display takes both memory readings at that terminal snapshot.
/// Pump durations cover the full calls, including the terminal pump. Persistence and report building are deferred.
/// </summary>
public sealed class RoundDiagnostics
{
    private readonly Func<DiagnosticsEnvironment> _environment;
    private readonly Func<MemorySnapshot> _memory;
    private DiagnosticsEnvironment? _roundEnvironment;
    private MemorySnapshot? _startMemory;
    private MemorySnapshot? _endMemory;
    private int _tickAtLastPump;
    private int _currentTick;

    public RoundDiagnostics(DiagnosticsLevel level, Func<DiagnosticsEnvironment> environment, Func<MemorySnapshot> memory)
    {
        if (level == DiagnosticsLevel.Off)
        {
            throw new ArgumentOutOfRangeException(nameof(level), "diagnostics that are off have no RoundDiagnostics");
        }

        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(memory);
        Level = level;
        _environment = environment;
        _memory = memory;
        Recorder = level == DiagnosticsLevel.Samples ? new BoundedInputRecorder() : null;
    }

    public DiagnosticsLevel Level { get; }

    public long RoundId { get; private set; } = LocalPracticeSession.NoRound;

    public bool Capturing { get; private set; }

    /// <summary>Null below <see cref="DiagnosticsLevel.Samples"/>.</summary>
    public BoundedInputRecorder? Recorder { get; }

    public IInputEvidenceSink Sink => Recorder is null ? NullInputEvidenceSink.Instance : Recorder;

    public ShotTimingTracker Shots { get; } = new();

    public FrameStats Frames { get; } = new();

    public PumpStats Pumps { get; } = new();

    public LatencyHistogram RenderCpuUs { get; } = new();

    public LatencyHistogram RenderGpuUs { get; } = new();

    /// <summary>Left-button shoot presses the input tap saw while the presented snapshot was running.</summary>
    public long TapPresses { get; private set; }

    public long RouterSubmitted { get; private set; }

    public long RouterIgnoredOutsideArena { get; private set; }

    /// <summary>Null below <see cref="DiagnosticsLevel.Samples"/>, where no tap counts presses.</summary>
    public bool? InputConsistent => Recorder is null ? null : TapPresses == RouterSubmitted + RouterIgnoredOutsideArena;

    /// <summary>Starts capture on a round's first running snapshot and stops it on that round's terminal snapshot.</summary>
    public void OnSnapshot(SessionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.State == SessionStates.Running && snapshot.RoundId != RoundId)
        {
            Begin(snapshot.RoundId);
        }

        if (!Capturing || snapshot.RoundId != RoundId)
        {
            return;
        }

        _currentTick = snapshot.Tick;
        if (snapshot.State is SessionStates.Completed or SessionStates.Aborted)
        {
            Capturing = false;
            _endMemory = _memory();
        }
    }

    /// <summary>Times a practice pump that starts, advances or ends a round. A separate Stop never adds a pump.</summary>
    public void Pump(ISessionClient session)
    {
        ArgumentNullException.ThrowIfNull(session);
        bool runningAtEntry = Capturing;
        long previousRoundId = RoundId;
        long start = Stopwatch.GetTimestamp();
        session.Pump();
        if (runningAtEntry || RoundId != previousRoundId)
        {
            RecordPump((long)Stopwatch.GetElapsedTime(start).TotalMicroseconds);
        }
    }

    /// <summary>Records an externally timed pump while capture is active.</summary>
    public void OnPumped(long durationUs)
    {
        if (Capturing)
        {
            RecordPump(durationUs);
        }
    }

    private void RecordPump(long durationUs)
    {
        Pumps.OnPump(durationUs, _currentTick - _tickAtLastPump);
        _tickAtLastPump = _currentTick;
    }

    public void OnFrame(long nowUs, long processUs)
    {
        if (Capturing)
        {
            Frames.OnFrame(nowUs, processUs);
        }
    }

    /// <summary>Renderer-reported times; zero means the renderer does not report them.</summary>
    public void OnRenderTimes(long cpuUs, long gpuUs)
    {
        if (!Capturing)
        {
            return;
        }

        if (cpuUs > 0)
        {
            RenderCpuUs.Add(cpuUs);
        }

        if (gpuUs > 0)
        {
            RenderGpuUs.Add(gpuUs);
        }
    }

    public void OnTapPress() => TapPresses += Capturing ? 1 : 0;

    public void OnRouted(bool insideArena)
    {
        if (!Capturing)
        {
            return;
        }

        if (insideArena)
        {
            RouterSubmitted++;
        }
        else
        {
            RouterIgnoredOutsideArena++;
        }
    }

    public DiagnosticsReport Build(CompletedRound round, DateTimeOffset recordedAt)
    {
        ArgumentNullException.ThrowIfNull(round);
        return Build(round.Result, round.RulesetId, recordedAt);
    }

    /// <summary>Local study only. No practice round, replay, input samples or identity fields.</summary>
    public DiagnosticsReport BuildRankedTiming(SessionResultDto result, DateTimeOffset recordedAt)
    {
        if (Level != DiagnosticsLevel.Timing || result.RoundId != RoundId)
            throw new InvalidOperationException("Expected this ranked round's timing session.");
        return Build(result, RulesetCatalog.ChaosClickV1Id, recordedAt);
    }

    private DiagnosticsReport Build(SessionResultDto r, string rulesetId, DateTimeOffset recordedAt)
    {
        DiagnosticsEnvironment environment = _roundEnvironment ?? _environment();
        MemorySnapshot end = _endMemory ?? _memory();
        MemorySnapshot start = _startMemory ?? end;
        List<double[]>? samples = null;
        if (Recorder is { } recorder)
        {
            samples = new List<double[]>(recorder.Stored);
            foreach (InputSample s in recorder.Samples)
            {
                samples.Add(new double[] { (int)s.Kind, s.TimestampUs, s.X, s.Y });
            }
        }

        return new DiagnosticsReport(
            DiagnosticsSerializer.SchemaVersion,
            r.RoundId,
            rulesetId,
            r.RulesHash,
            r.Terminal,
            r.AbortReason,
            recordedAt.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            environment,
            new FrameSection(Frames.IntervalUs.Summarize(), Frames.ProcessUs.Summarize(), Frames.Stalls, Frames.LongStalls),
            new PumpSection(Pumps.DurationUs.Summarize(), new List<long>(Pumps.TicksPerPump), Pumps.MaxTicks),
            new ShotSection(
                Shots.Submitted,
                Shots.Resolved,
                Shots.Unresolved,
                Shots.AwaitingPostDraw,
                Shots.PendingOverflow,
                Shots.Rejected,
                Shots.CallbackToDecision.Summarize(),
                Shots.DecisionToPostDraw.Summarize(),
                Shots.CallbackToPostDraw.Summarize(),
                Shots.PresentedLag.Summarize()),
            new InputSection(
                Recorder is null ? null : TapPresses,
                RouterSubmitted,
                RouterIgnoredOutsideArena,
                InputConsistent,
                Recorder?.Stored ?? 0,
                Kind(InputSampleKind.Motion),
                Kind(InputSampleKind.Press),
                Kind(InputSampleKind.Release)),
            new MemorySection(start, end),
            RenderCpuUs.Count + RenderGpuUs.Count == 0 ? null : new RenderSection(RenderCpuUs.Summarize(), RenderGpuUs.Summarize()),
            samples);
    }

    private InputKindSection? Kind(InputSampleKind kind) =>
        Recorder is { } r ? new InputKindSection(r.Total(kind), r.Dropped(kind), r.Interval(kind).Summarize()) : null;

    internal void Begin(long roundId)
    {
        RoundId = roundId;
        Capturing = true;
        _tickAtLastPump = 0;
        _currentTick = 0;
        TapPresses = 0;
        RouterSubmitted = 0;
        RouterIgnoredOutsideArena = 0;
        Recorder?.Reset(roundId);
        Shots.Reset();
        Frames.Reset();
        Pumps.Reset();
        RenderCpuUs.Clear();
        RenderGpuUs.Clear();
        _roundEnvironment = _environment();
        _startMemory = _memory();
        _endMemory = null;
    }
}
