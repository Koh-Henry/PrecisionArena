using System;
using System.Collections.Generic;
using System.Linq;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

/// <summary>The same timestamped clicks, pumped at different frame rates, must give identical outcomes, results and replay bytes.</summary>
public class SessionSchedulingTests
{
    private static readonly Corpus Clicks = Corpus.Build();

    public static TheoryData<string, long[]> Schedules()
    {
        var data = new TheoryData<string, long[]>();
        foreach (int fps in new[] { 30, 60, 144, 240 })
        {
            data.Add($"{fps} fps", Frames(_ => 1_000_000L / fps));
        }

        var random = new Random(1234);
        data.Add("jitter", Frames(_ => random.Next(500, 200_001)));
        return data;
    }

    [Theory]
    [MemberData(nameof(Schedules))]
    public void Outcomes_results_and_replay_bytes_do_not_depend_on_frame_timing(string name, long[] frames)
    {
        (List<string> outcomes, SessionResultDto result, string replay, bool selfCheck) = Play(frames);
        (List<string> reference, SessionResultDto referenceResult, string referenceReplay, _) = Play(Frames(_ => 1_000_000L / 120));

        Assert.True(selfCheck, name);
        Assert.Equal(Clicks.Expected, outcomes);
        Assert.Equal(reference, outcomes);
        Assert.Equal(referenceResult, result);
        Assert.Equal(referenceReplay, replay);
        Assert.True(result.Hits > 20, $"corpus should hit regularly, got {result.Hits}");
    }

    private static long[] Frames(Func<int, long> interval)
    {
        var frames = new List<long>();
        long t = 0;
        for (int i = 0; t < 64_000_000; i++)
        {
            t += interval(i);
            frames.Add(t);
        }

        return frames.ToArray();
    }

    private static (List<string>, SessionResultDto, string, bool) Play(long[] frames)
    {
        var d = new Driver();
        d.Session.Start(PracticeRequests.For(PracticeMode.Moving));
        d.Session.Pump();
        var factory = new ShotRequestFactory();
        factory.Reset(d.Session.RoundId);
        int next = 0;
        long previous = 0;
        foreach (long frame in frames)
        {
            // Input callbacks of this frame arrive before its pump, stamped (previous, frame].
            while (next < Clicks.Shots.Count && Clicks.Shots[next].TimestampUs <= frame)
            {
                (long ts, int x, int y) = Clicks.Shots[next++];
                Assert.True(ts > previous);
                d.Session.SubmitShot(factory.Next(ts, x, y, 0));
            }

            d.PumpAt(frame);
            previous = frame;
            if (d.Session.Phase == SessionPhase.Completed)
            {
                break;
            }
        }

        List<string> outcomes = d.Log.Shots.Select(o => $"{o.Sequence}:{o.Status}:{o.Reason}:{o.AcceptedTick}:{o.TargetId}").ToList();
        CompletedRound round = d.Session.LastRound!;
        return (outcomes, Assert.Single(d.Log.Results), ReplaySerializer.Serialize(round.Replay), round.SelfCheck.Passed);
    }

    /// <summary>Clicks planned against a reference simulation (seed 0, moving): mostly hits at varied delays, some misses and same-tick repeats.</summary>
    private sealed record Corpus(List<(long TimestampUs, int X, int Y)> Shots, List<string> Expected)
    {
        public static Corpus Build()
        {
            Ruleset rules = Ruleset.MovingClickV1;
            var sim = new RoundSimulation(rules, new PracticeTargetSource(0, rules));
            int[] delays = { 7, 33, 61, 150, 12 };
            var shots = new List<(long, int, int)>();
            var expected = new List<string>();
            int sequence = 0;
            int planned = -1;
            int lastId = -1;
            int count = 0;
            for (int tick = 0; tick < rules.DurationTicks; tick++)
            {
                sim.AdvanceTo(tick);
                if (sim.ActiveTarget is { } spawn && spawn.Id != lastId)
                {
                    lastId = spawn.Id;
                    planned = tick + delays[count++ % delays.Length];
                }

                if (tick != planned)
                {
                    continue;
                }

                int x = sim.ActiveTarget is { } active ? sim.CenterXOf(active, tick) : 100 * 256;
                int y = sim.ActiveTarget?.Cy ?? 500 * 256;
                if (count % 4 == 0)
                {
                    x = Math.Clamp(x + (3 * 32 * 256), 0, PayloadLimits.MaxXExclusive - 1);
                }

                // Offsets stay inside the tick (≥ 8,333 µs long) and increase across same-tick repeats, like real callbacks.
                int repeats = count % 6 == 0 ? 2 : 1;
                long offset = (count * 997L) % 7_000;
                for (int r = 0; r < repeats; r++)
                {
                    long ts = Driver.TimestampFor(tick) + offset + (r * 500);
                    ShotDecision decision = sim.Submit(new AcceptedShot(sequence, tick, x, y));
                    expected.Add($"{sequence}:{SessionMapper.Name(decision.Status)}:{(decision.Reason is { } reason ? SessionMapper.Name(reason) : null)}:{decision.Tick}:{decision.TargetId}");
                    shots.Add((ts, x, y));
                    sequence++;
                }
            }

            return new Corpus(shots, expected);
        }
    }
}
