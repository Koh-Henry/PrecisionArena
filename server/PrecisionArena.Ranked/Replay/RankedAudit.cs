using System;
using System.Collections.Generic;
using System.Globalization;
using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked;

/// <summary>
/// Audits a stored ranked round (spec "Replay and audit"). It pins the rules and the board, regenerates every target
/// from the round key, and re-applies every recorded timing decision from the recorded numbers with the functions the
/// round used, without re-estimating any clock. Then it re-runs the replay with <see cref="ReplayRunner"/>; a replay
/// the runner refuses as unsupported or structurally invalid is reported as a mismatch, not thrown.
/// </summary>
public static class RankedAudit
{
    public const int MaxMismatches = 100;

    private static readonly Ruleset Rules = Ruleset.ChaosClickV1;

    public static ReplayReport Verify(RankedRoundRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var mismatches = new Mismatches();
        CheckPins(record, mismatches);

        byte[]? key = ReadKey(record.Envelope.RoundKey);
        if (key is null)
        {
            mismatches.Add("roundKey: missing");
            return mismatches.Report();
        }

        CheckTargets(record, key, mismatches);
        CheckShots(record, mismatches);
        foreach (string mismatch in RunReplay(record.Replay))
        {
            mismatches.Add("replay: " + mismatch);
        }

        return mismatches.Report();
    }

    /// <summary>The replay runner's mismatches, or the reason it refused to run the replay.</summary>
    private static IReadOnlyList<string> RunReplay(ReplayRecord replay)
    {
        try
        {
            return ReplayRunner.Run(replay).Mismatches;
        }
        catch (Exception ex) when (ex is InvalidReplayException or UnsupportedReplayException)
        {
            return new[] { ex.Message };
        }
    }

    private static void CheckPins(RankedRoundRecord r, Mismatches m)
    {
        RankedEnvelope e = r.Envelope;
        if (r.Replay.Ruleset != Rules)
        {
            m.Add("ruleset: not chaos_click_v1");
        }

        // The board is keyed by the timing version alone, so version 1 must mean v1's values.
        if (e.Timing.Version != TimingRules.V1.Version)
        {
            m.Add($"timing: unknown version {e.Timing.Version}");
        }
        else if (e.Timing != TimingRules.V1)
        {
            m.Add("timing: not timing rules v1");
        }

        // A board id keeps the first 16 characters of the rules hash, so a shorter hash names no board.
        string hash = r.Replay.RulesetHash;
        string? board = hash.Length >= 16 ? RankedBoard.IdFor(hash, e.GeneratorVersion, e.Timing.Version) : null;
        m.Check("boardId", board, e.BoardId);
        if (!e.IsSupportedFormat())
        {
            m.Add($"formatVersion: expected 2 or {RankedEnvelope.CurrentFormatVersion}, got {e.FormatVersion}");
        }

        if (r.TerminalName() is null)
        {
            m.Add("envelope.end.terminal: state or abort reason disagrees with replay");
        }

        if (e.End.AtUs < 0)
        {
            m.Add("envelope.end.atUs: before round start");
        }

        for (int i = 0; i < e.Pings.Count; i++)
        {
            PingSample sample = e.Pings[i];
            if (sample.ReceivedUs < sample.SentUs || (e.FormatVersion != 2 && sample.ReceivedUs > e.End.AtUs))
            {
                m.Add($"envelope.pings[{i}]: reply before send or after round end");
            }
        }

        if (!RankedTransports.IsKnown(e.Transport))
        {
            m.Add($"transport: expected a known transport, got {e.Transport}");
        }

        m.Check("generatorVersion", RankedTargetSource.GeneratorVersion, e.GeneratorVersion);

        // Ranked targets come from the round key; a seed would make the replay runner draw practice targets.
        if (r.Replay.Seed is not null)
        {
            m.Add("replay.seed: ranked replays carry no seed");
        }
    }

    /// <summary>The key's bytes when it is 64 lowercase hex characters, or null.</summary>
    private static byte[]? ReadKey(string? hex)
    {
        if (hex is null || hex.Length != RankedTargetSource.KeyBytes * 2)
        {
            return null;
        }

        foreach (char c in hex)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return null;
            }
        }

        return Convert.FromHexString(hex);
    }

    private static void CheckTargets(RankedRoundRecord r, byte[] key, Mismatches m)
    {
        var source = new RankedTargetSource(key, Rules);
        IReadOnlyList<ReplayTarget> replay = r.Replay.Targets;
        for (int i = 0; i < replay.Count; i++)
        {
            ReplayTarget t = replay[i];
            TargetSpawn expected = source.Next(i, t.SpawnTick);
            CheckGenerated(m, i, "cx", expected.Cx == t.Cx);
            CheckGenerated(m, i, "cy", expected.Cy == t.Cy);
            CheckGenerated(m, i, "dir", expected.Dir == t.Dir);
            CheckGenerated(m, i, "motionSeed", expected.MotionSeed == t.MotionSeed);
        }

        RankedEnvelope e = r.Envelope;
        IReadOnlyList<RankedTargetRecord> targets = e.Targets;

        // Aborted in the countdown: the simulation drew target 0, but it never spawned.
        bool countdownAbort = targets.Count == 0 && replay.Count == 1 && e.End.Terminal == RoundState.Aborted;
        if (targets.Count != replay.Count && !countdownAbort)
        {
            m.Add($"envelope.targets.count: expected {replay.Count}, got {targets.Count}");
        }

        for (int i = 0; i < targets.Count; i++)
        {
            m.Check($"envelope.targets[{i}].targetId", i, targets[i].TargetId);
            if (targets[i].SpawnUs > e.End.AtUs)
            {
                m.Add($"envelope.end.atUs: before target {i}");
            }

            if (i < replay.Count && targets[i].RoundTick != replay[i].SpawnTick)
            {
                m.Add($"envelope.targets[{i}]: does not match replay targets[{i}]");
            }
        }

        if (targets.Count > 0)
        {
            if (targets[0].SpawnUs < RankedRound.CountdownUs)
            {
                m.Add("envelope.targets[0].spawnUs: before countdown finished");
            }

            m.Check("envelope.targets[0].roundTick", 0, targets[0].RoundTick);
            m.Check("envelope.targets[0].startTick", 0, targets[0].StartTick);
        }
    }

    private static void CheckGenerated(Mismatches m, int i, string field, bool matches)
    {
        if (!matches)
        {
            m.Add($"targets[{i}].{field}: does not match the round key");
        }
    }

    /// <summary>
    /// Walks the shots in the order the round judged them. A sequence is consumed exactly as the round consumes it,
    /// and the replay holds exactly the shots recorded as passed, in order.
    /// </summary>
    private static void CheckShots(RankedRoundRecord r, Mismatches m)
    {
        RankedEnvelope e = r.Envelope;
        IReadOnlyList<RankedTargetRecord> targets = e.Targets;
        IReadOnlyList<ReplayShot> replayShots = r.Replay.Shots;
        int active = 0;
        int lastSequence = -1;
        int cursor = 0;
        int pingCount = 0;
        long lastHandledUs = 0;
        int simulationTick = 0;
        (int Earliest, int Latest)? deadline = null;
        bool endedOnHit = false;
        for (int i = 0; i < e.Shots.Count; i++)
        {
            RankedShotRecord s = e.Shots[i];
            string p = $"envelope.shots[{i}]";
            long handledUs = s.HandledUs ?? s.ArrivalUs;
            if (s.ArrivalUs < 0 || handledUs < s.ArrivalUs || handledUs < lastHandledUs
                || (e.FormatVersion == 2 && s.HandledUs.HasValue))
            {
                m.Add($"{p}.handledUs: invalid receipt or processing order");
            }

            if (handledUs > e.End.AtUs || endedOnHit)
            {
                m.Add($"envelope.end.atUs: shot {i} after round end");
            }

            if (handledUs >= RankedRound.CountdownUs && (targets.Count == 0 || handledUs < targets[0].SpawnUs))
            {
                m.Add($"{p}.handledUs: advancing past countdown must spawn a target");
            }

            lastHandledUs = handledUs;
            if (targets.Count > 0 && handledUs >= targets[active].SpawnUs)
            {
                RankedTargetRecord current = targets[active];
                int now = ClockAt(current, handledUs);
                if (now >= Rules.DurationTicks - current.RoundTick)
                {
                    deadline ??= CheckWait(e, current, handledUs, s.PingCount, ref pingCount, m);
                    if (now >= deadline.Value.Latest)
                    {
                        m.Add($"{p}.deadline: round already completed");
                    }
                }
            }

            CheckSamples(e, p, s.PingCount, handledUs, ref pingCount, m);

            if (targets.Count == 0 || s.ArrivalUs < targets[0].SpawnUs)
            {
                // The countdown: nothing is judged, and the sequence is not consumed.
                m.Check($"{p}.serverClock", null, s.ServerClock);
                m.Check($"{p}.age", null, s.Age);
                m.Check($"{p}.passed", false, s.Passed);
                m.Check($"{p}.reason", RankedRejectReasons.NotRunning, s.Reason);
                CheckNotPassed(m, p, s);
                continue;
            }

            RankedTargetRecord target = targets[active];
            int clock = ClockAt(target, s.ArrivalUs);
            m.Check($"{p}.serverClock", clock, s.ServerClock);

            var facts = new ShotFacts(
                s.ClaimedRoundId == e.RoundId,
                s.Sequence,
                lastSequence,
                s.TargetId,
                target.TargetId,
                s.TargetTick,
                target.StartTick,
                clock,
                target.RoundTick,
                e.Timing.MaxAgeTicks,
                Rules.DurationTicks);
            lastSequence = facts.NextSequence;
            m.Check($"{p}.age", facts.Age, s.Age);

            string? reason = ShotChecks.FirstFailure(facts);
            m.Check($"{p}.passed", reason is null, s.Passed);
            m.Check($"{p}.reason", reason, s.Reason);

            // Follow the recorded Passed flag, so a disagreement is reported once and the replay cursor stays in step.
            if (!s.Passed)
            {
                CheckNotPassed(m, p, s);
                continue;
            }

            // A ping count out of range is reported above; clamped, it still gives a window to compare.
            int pings = Math.Clamp(s.PingCount, 0, e.Pings.Count);
            int window = e.Timing.Window(RttMath.EstimateTicks(e.Pings, pings, e.Timing.PingWindow));
            int roundTick = facts.RoundTick;
            m.Check($"{p}.window", window, s.Window);
            m.Check($"{p}.roundTick", roundTick, s.RoundTick);

            // The simulation's own decision is the replay's to check: ReplayRunner re-runs every submitted shot.
            ReplayShot? submitted = cursor < replayShots.Count ? replayShots[cursor] : null;
            if (submitted is null
                || (submitted.Sequence, submitted.Tick, submitted.X, submitted.Y) != (s.Sequence, roundTick, s.X, s.Y))
            {
                m.Add($"{p}: does not match replay shots[{cursor}]");
            }

            cursor++;
            simulationTick = Math.Max(simulationTick, roundTick);
            if (submitted?.Status != ShotStatus.Hit)
            {
                m.Check($"{p}.charge", 0, s.Charge);
                continue;
            }

            int charge = facts.HitCharge(window);
            m.Check($"{p}.charge", charge, s.Charge);

            if (target.EndWait is not null && deadline is null)
            {
                m.Add($"envelope.targets[{active}].endWait: hit before the wait");
            }

            simulationTick = roundTick + 1;
            endedOnHit = simulationTick == Rules.DurationTicks;
            if (endedOnHit)
            {
                m.Check("envelope.end.atUs", handledUs, e.End.AtUs);
                m.Check("envelope.end.terminal", RoundState.Completed, e.End.Terminal);
                m.Check($"{p}.pingCount", e.Pings.Count, s.PingCount);
            }
            else if (active + 1 < targets.Count)
            {
                deadline = null;
                active++;
                m.Check($"envelope.targets[{active}].startTick", charge, targets[active].StartTick);
                m.Check($"envelope.targets[{active}].roundTick", roundTick + 1, targets[active].RoundTick);
                m.Check($"envelope.targets[{active}].spawnUs", handledUs, targets[active].SpawnUs);
            }
            else
            {
                m.Add($"{p}: hit has no following target");
            }
        }

        // Only submissions and the advance after a hit move the simulation before completion.
        if (e.End.Terminal == RoundState.Aborted)
        {
            m.Check("replay.terminal.tick", simulationTick, r.Replay.Terminal.Tick);
        }

        if (targets.Count > 0 && !endedOnHit)
        {
            RankedTargetRecord last = targets[active];
            bool completed = e.End.Terminal == RoundState.Completed;
            if (last.EndWait is not null || completed)
            {
                deadline ??= CheckWait(e, last, e.End.AtUs, e.Pings.Count, ref pingCount, m);
                if (completed && ClockAt(last, e.End.AtUs) < deadline.Value.Earliest)
                {
                    m.Add("envelope.end.atUs: completed before the deadline");
                }
            }
        }

        for (int j = cursor; j < replayShots.Count; j++)
        {
            m.Add($"shots[{j}]: matches no envelope shot");
        }
    }

    private static int ClockAt(RankedTargetRecord target, long atUs) =>
        target.StartTick + RankedTicks.FromMicroseconds(atUs - target.SpawnUs);

    private static void CheckSamples(RankedEnvelope e, string path, int count, long atUs, ref int seen, Mismatches m)
    {
        if (count < seen || count > e.Pings.Count)
        {
            m.Add($"{path}.pingCount: expected between {seen} and {e.Pings.Count}, got {count}");
            return;
        }

        // V2 could record a scheduler timestamp taken before a concurrent reply acquired the lock.
        for (; seen < count; seen++)
        {
            if (e.FormatVersion != 2 && e.Pings[seen].ReceivedUs > atUs)
            {
                m.Add($"{path}.pingCount: includes future reply {seen}");
            }
        }
    }

    private static (int Earliest, int Latest) CheckWait(
        RankedEnvelope e, RankedTargetRecord target, long byUs, int available, ref int seen, Mismatches m)
    {
        int end = Rules.DurationTicks - target.RoundTick;
        string path = $"envelope.targets[{target.TargetId}].endWait";
        if (e.FormatVersion == 2)
        {
            if (target.EndWait is not null)
            {
                m.Add($"{path}: unexpected in format 2");
            }

            // V2 froze an unknown prefix between the preceding decision and this one.
            int earliest = int.MaxValue;
            int latest = int.MinValue;
            int limit = Math.Clamp(available, seen, e.Pings.Count);
            for (int count = seen; count <= limit; count++)
            {
                int candidate = end + e.Timing.EndWait(RttMath.EstimateTicks(e.Pings, count, e.Timing.PingWindow));
                earliest = Math.Min(earliest, candidate);
                latest = Math.Max(latest, candidate);
            }

            return (earliest, latest);
        }

        if (target.EndWait is not { } wait)
        {
            m.Add($"{path}: missing deadline evidence");
            return (end, end);
        }

        if (wait.BeganUs < target.SpawnUs || wait.BeganUs > byUs || ClockAt(target, wait.BeganUs) < end)
        {
            m.Add($"{path}.beganUs: outside the end wait");
        }

        CheckSamples(e, path, wait.PingCount, wait.BeganUs, ref seen, m);
        int deadline = end + e.Timing.EndWait(RttMath.EstimateTicks(e.Pings, seen, e.Timing.PingWindow));
        if (ClockAt(target, wait.BeganUs) >= deadline)
        {
            // Entering and finishing the wait happen in the same advance.
            m.Check($"{path}.pingCount", e.Pings.Count, wait.PingCount);
            m.Check("envelope.end.atUs", wait.BeganUs, e.End.AtUs);
            m.Check("envelope.end.terminal", RoundState.Completed, e.End.Terminal);
        }

        return (deadline, deadline);
    }

    /// <summary>A shot the round did not pass on has no window, no round tick and no charge.</summary>
    private static void CheckNotPassed(Mismatches m, string p, RankedShotRecord s)
    {
        m.Check($"{p}.window", null, s.Window);
        m.Check($"{p}.roundTick", null, s.RoundTick);
        m.Check($"{p}.charge", 0, s.Charge);
    }

    private sealed class Mismatches
    {
        private readonly List<string> _list = new();

        public void Add(string mismatch)
        {
            if (_list.Count < MaxMismatches)
            {
                _list.Add(mismatch);
            }
        }

        public void Check<T>(string name, T expected, T actual)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                Add($"{name}: expected {Format(expected)}, got {Format(actual)}");
            }
        }

        public ReplayReport Report() => new(_list);

        private static string Format<T>(T value) => value switch
        {
            null => "null",
            bool b => b ? "true" : "false",
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null",
        };
    }
}
