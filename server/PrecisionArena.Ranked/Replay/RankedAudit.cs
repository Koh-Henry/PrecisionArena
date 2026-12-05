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
        m.Check("formatVersion", RankedEnvelope.CurrentFormatVersion, e.FormatVersion);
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
            if (i < replay.Count && targets[i].RoundTick != replay[i].SpawnTick)
            {
                m.Add($"envelope.targets[{i}]: does not match replay targets[{i}]");
            }
        }

        if (targets.Count > 0)
        {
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
        for (int i = 0; i < e.Shots.Count; i++)
        {
            RankedShotRecord s = e.Shots[i];
            string p = $"envelope.shots[{i}]";
            if (s.PingCount < pingCount || s.PingCount > e.Pings.Count)
            {
                m.Add($"{p}.pingCount: expected between {pingCount} and {e.Pings.Count}, got {s.PingCount}");
            }
            else
            {
                pingCount = s.PingCount;
            }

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
            int clock = target.StartTick + RankedTicks.FromMicroseconds(s.ArrivalUs - target.SpawnUs);
            int age = clock - s.TargetTick;
            m.Check($"{p}.serverClock", clock, s.ServerClock);
            m.Check($"{p}.age", age, s.Age);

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
            if (facts.RoundMatches && s.Sequence > lastSequence)
            {
                lastSequence = s.Sequence;
            }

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
            int roundTick = target.RoundTick + s.TargetTick;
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
            if (submitted?.Status != ShotStatus.Hit)
            {
                m.Check($"{p}.charge", 0, s.Charge);
                continue;
            }

            int charge = Math.Max(0, age - window);
            m.Check($"{p}.charge", charge, s.Charge);

            // The next target spawns when the hit arrived; a hit that completes the round spawns none.
            if (active + 1 < targets.Count)
            {
                active++;
                m.Check($"envelope.targets[{active}].startTick", charge, targets[active].StartTick);
                m.Check($"envelope.targets[{active}].roundTick", roundTick + 1, targets[active].RoundTick);
                m.Check($"envelope.targets[{active}].spawnUs", s.ArrivalUs, targets[active].SpawnUs);
            }
        }

        for (int j = cursor; j < replayShots.Count; j++)
        {
            m.Add($"shots[{j}]: matches no envelope shot");
        }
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
