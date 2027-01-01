using System;
using System.Collections.Generic;
using System.Linq;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Ranked.Tests;

public class RankedRoundFeedTests
{
    private static RoundHarness Started()
    {
        var h = new RoundHarness();
        h.Round.Advance(RoundHarness.StartUs + RankedRound.CountdownUs);
        return h;
    }

    [Fact]
    public void Countdown_lasts_three_seconds_then_target_0_spawns_at_round_tick_0()
    {
        var h = new RoundHarness();
        Assert.Empty(h.Round.Advance(RoundHarness.StartUs + 2_999_999));
        Assert.Equal(RankedPhase.Countdown, h.Round.Phase);
        var events = h.Round.Advance(RoundHarness.StartUs + 3_000_000);
        Assert.Equal(
            new RankedEvent[] { new TargetSpawnedEvent(0, 0, 0, new ChaosMotion(RoundHarness.Expected(0, 0), Ruleset.ChaosClickV1).State) },
            events);
        Assert.Equal(RankedPhase.Running, h.Round.Phase);
    }

    private static List<(int Clock, ChaosState State)> ReferenceChanges(int upTo)
    {
        var motion = new ChaosMotion(RoundHarness.Expected(0, 0), Ruleset.ChaosClickV1);
        var list = new List<(int, ChaosState)>();
        for (int c = 1; c <= upTo; c++)
        {
            int before = motion.Changes;
            motion.Step();
            if (motion.Changes > before)
            {
                list.Add((c, motion.State));
            }
        }

        return list;
    }

    [Fact]
    public void Changes_are_sent_when_the_server_clock_reaches_them()
    {
        var expected = ReferenceChanges(600);
        Assert.NotEmpty(expected);

        var h = Started();
        var events = h.AdvanceToClock(0, 600);
        Assert.Equal(
            expected.Select(e => (RankedEvent)new TargetChangedEvent(0, e.Clock, e.State)).ToList(),
            events.ToList());

        int first = expected[0].Clock;
        var other = Started();
        Assert.DoesNotContain(other.AdvanceToClock(0, first - 1), e => e is TargetChangedEvent);
        Assert.Contains(other.AdvanceToClock(0, first), e => e is TargetChangedEvent { TargetTick: var t } && t == first);
    }

    [Fact]
    public void The_round_completes_after_the_end_wait()
    {
        var h = Started();
        var early = h.AdvanceToClock(0, 7207);
        Assert.DoesNotContain(early, e => e is RoundEndedEvent);
        Assert.Equal(RankedPhase.Ending, h.Round.Phase);

        var events = h.AdvanceToClock(0, 7208);
        var ended = Assert.IsType<RoundEndedEvent>(events[^1]);
        Assert.Equal(RoundState.Completed, ended.Result.Terminal);
        Assert.Equal(0, ended.Result.Score);
        Assert.Null(ended.AbortReason);
        Assert.Equal(RankedPhase.Completed, h.Round.Phase);
    }

    [Fact]
    public void No_change_is_sent_at_or_after_round_tick_7200()
    {
        var h = Started();
        var events = h.AdvanceToClock(0, 7300);
        Assert.Contains(events, e => e is TargetChangedEvent);
        Assert.All(events.OfType<TargetChangedEvent>(), e => Assert.True(e.TargetTick < 7200));
    }

    [Fact]
    public void A_change_that_lands_exactly_on_round_tick_7200_is_suppressed()
    {
        long spawnUs = RoundHarness.StartUs + RankedRound.CountdownUs;
        for (int i = 0; i < 400; i++)
        {
            byte[] key = RoundHarness.Key.ToArray();
            key[31] = (byte)(key[31] ^ i);
            key[30] = (byte)(i >> 8);
            var motion = new ChaosMotion(new RankedTargetSource(key, Ruleset.ChaosClickV1).Next(0, 0), Ruleset.ChaosClickV1);
            var ticks = new List<int>();
            for (int c = 1; c <= 7200; c++)
            {
                int before = motion.Changes;
                motion.Step();
                if (motion.Changes > before)
                {
                    ticks.Add(c);
                }
            }

            if (ticks[^1] != 7200)
            {
                continue;
            }

            var setup = new RoundHarness().Setup with { RoundKey = key };
            var round = new RankedRound(setup, RoundHarness.StartUs);
            round.Advance(spawnUs);
            var events = round.Advance(spawnUs + RankedTicks.ToMicroseconds(7300));
            Assert.Equal(ticks.Where(t => t < 7200).ToList(), events.OfType<TargetChangedEvent>().Select(e => e.TargetTick).ToList());
            return;
        }

        Assert.Fail("No key with a change at tick 7200 was found.");
    }

    [Fact]
    public void Advance_after_the_end_returns_nothing()
    {
        var h = Started();
        h.AdvanceToClock(0, 7300);
        Assert.Empty(h.Round.Advance(RoundHarness.StartUs + 100_000_000));
    }

    [Fact]
    public void Record_is_unavailable_while_running()
    {
        var h = Started();
        Assert.Throws<InvalidOperationException>(() => h.Round.Record);
    }

    [Fact]
    public void A_completed_record_carries_the_round_identity()
    {
        var h = Started();
        h.AdvanceToClock(0, 7300);
        var record = h.Round.Record;
        var env = record.Envelope;
        Assert.Equal(42, env.RoundId);
        Assert.Equal(h.Setup.SteamId, env.SteamId);
        Assert.Equal(RankedBoard.CurrentId, env.BoardId);
        Assert.Equal("000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f", env.RoundKey);
        Assert.Equal(1, env.GeneratorVersion);
        Assert.Equal(TimingRules.V1, env.Timing);
        Assert.Equal(new RankedTargetRecord(0, 0, 0, 3_000_000)
        {
            EndWait = new RankedEndWait(3_000_000 + RankedTicks.ToMicroseconds(7300), 8),
        }, Assert.Single(env.Targets));
        Assert.Equal(8, env.Pings.Count);
        Assert.All(env.Pings, p => Assert.True(p.SentUs < 0 && p.ReceivedUs < 0));
        Assert.Equal(new PingSample(-2_000_000, -1_970_000), env.Pings[0]);
        Assert.Equal(3_000_000 + RankedTicks.ToMicroseconds(7300), env.End.AtUs);
        Assert.Equal(RoundState.Completed, env.End.Terminal);
        Assert.Null(record.Replay.Seed);
        Assert.Equal(RoundHarness.Expected(0, 0).MotionSeed, record.Replay.Targets[0].MotionSeed);
    }

    [Fact]
    public void The_round_copies_the_ping_list_and_uses_new_pings_for_the_estimate()
    {
        var live = new List<PingSample>(new RoundHarness().Setup.RecentPings);
        var setup = new RoundHarness().Setup with { RecentPings = live };
        var round = new RankedRound(setup, RoundHarness.StartUs);
        live.Clear();
        round.NotePing(new PingSample(RoundHarness.StartUs, RoundHarness.StartUs + 500_000));
        long spawn = RoundHarness.StartUs + RankedRound.CountdownUs;
        round.Advance(spawn);
        // 500 ms is 60 ticks, so the end wait is min(60 + 4, 60) = 60.
        round.Advance(spawn + RankedTicks.ToMicroseconds(7259));
        Assert.Equal(RankedPhase.Ending, round.Phase);
        round.Advance(spawn + RankedTicks.ToMicroseconds(7260));
        Assert.Equal(RankedPhase.Completed, round.Phase);
        Assert.Equal(9, round.Record.Envelope.Pings.Count);
    }

    [Fact]
    public void Board_id_names_the_rules_generator_and_timing()
    {
        string hash = "0123456789abcdef" + new string('0', 48);
        Assert.Equal("chaos_click_v1/0123456789abcdef/g1/t1", RankedBoard.IdFor(hash, 1, 1));
        Assert.StartsWith("chaos_click_v1/" + RankedRound.RulesHash[..16], RankedBoard.CurrentId);
        Assert.Equal(42, new RoundHarness().Round.RoundId);
    }
}
