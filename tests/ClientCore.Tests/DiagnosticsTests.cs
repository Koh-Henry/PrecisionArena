using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using PrecisionArena.Protocol;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class ShotTimingTrackerTests
{
    private static ShotOutcomeDto Outcome(int sequence, string status, int acceptedTick) => new()
    {
        RoundId = 1,
        Sequence = sequence,
        AcceptedTick = acceptedTick,
        Status = status,
        Reason = status == ShotStatuses.Rejected ? ShotReasons.BeforeStart : null,
        TargetId = null,
        Hits = 0,
        Misses = 0,
    };

    [Fact]
    public void Pairs_submit_decision_and_post_draw()
    {
        var t = new ShotTimingTracker();
        t.OnSubmitted(0, callbackUs: 1_000, presentedTick: 10);
        t.OnSubmitted(1, callbackUs: 1_200, presentedTick: 10);
        t.OnResolved(Outcome(0, ShotStatuses.Hit, 12), nowUs: 9_000);
        t.OnResolved(Outcome(1, ShotStatuses.Rejected, 0), nowUs: 9_000);
        Assert.Equal((0, 2), (t.Unresolved, t.AwaitingPostDraw));
        t.OnPostDraw(15_000);

        Assert.Equal((2, 2, 1, 0, 0), (t.Submitted, t.Resolved, t.Rejected, t.Unresolved, t.AwaitingPostDraw));
        Assert.Equal(8_000 + 7_800, t.CallbackToDecision.Sum);
        Assert.Equal(2, t.DecisionToPostDraw.Count);
        Assert.Equal(14_000 + 13_800, t.CallbackToPostDraw.Sum);
        Assert.Equal(1, t.PresentedLag.Count);
        Assert.Equal(2, t.PresentedLag.Max);
    }

    [Fact]
    public void One_post_draw_closes_several_resolutions_and_leaves_unresolved_shots_pending()
    {
        var t = new ShotTimingTracker();
        t.OnSubmitted(0, 0, 0);
        t.OnSubmitted(1, 0, 0);
        t.OnSubmitted(2, 0, 0);
        t.OnResolved(Outcome(0, ShotStatuses.Miss, 1), 100);
        t.OnResolved(Outcome(1, ShotStatuses.Hit, 1), 100);
        t.OnResolved(Outcome(9, ShotStatuses.Hit, 1), 100);
        t.OnResolved(Outcome(0, ShotStatuses.Hit, 1), 100);
        t.OnPostDraw(300);

        Assert.Equal(2, t.Resolved);
        Assert.Equal(1, t.Unresolved);
        Assert.Equal(2, t.DecisionToPostDraw.Count);
        t.OnResolved(Outcome(2, ShotStatuses.Hit, 3), 400);
        Assert.Equal(0, t.Unresolved);
        Assert.Equal(1, t.AwaitingPostDraw);
    }

    [Fact]
    public void Pending_overflow_is_counted_and_reset_clears_it()
    {
        var t = new ShotTimingTracker();
        for (int i = 0; i < ShotTimingTracker.Capacity + 5; i++)
        {
            t.OnSubmitted(i, i, 0);
        }

        Assert.Equal(5, t.PendingOverflow);
        Assert.Equal(ShotTimingTracker.Capacity + 5, t.Submitted);
        t.Reset();
        Assert.Equal((0, 0, 0, 0), (t.Submitted, t.PendingOverflow, t.Unresolved, t.AwaitingPostDraw));
    }
}

public class RoundDiagnosticsTests
{
    private static readonly DiagnosticsEnvironment Env = new("debug", "4.7.2.stable.mono", "10.0.14", "Windows 10.0.26200", "cpu", "adapter", "vendor", "opengl3", "Enabled", 0, 240, "Windowed", "1280x720", 1, "samples", "default", 100, "ring", false, 1_234);

    private static SessionSnapshot Snap(long round, string state, int tick) => new()
    {
        RoundId = round,
        State = state,
        Tick = tick,
        SnapshotId = tick + 1,
        RulesHash = new string('a', 64),
        Targets = Array.Empty<VisibleTargetDto>(),
        Hits = 0,
        Misses = 0,
        Expired = 0,
    };

    private static RoundDiagnostics Make(DiagnosticsLevel level = DiagnosticsLevel.Samples) =>
        new(level, () => level == DiagnosticsLevel.Timing ? Env with { Diagnostics = "timing" } : Env, () => MemorySnapshot.Capture(4_096));

    [Fact]
    public void Off_has_no_diagnostics_object() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Make(DiagnosticsLevel.Off));

    [Fact]
    public void Captures_only_while_the_round_runs()
    {
        RoundDiagnostics d = Make();
        d.OnFrame(0, 100);
        d.OnTapPress();
        d.OnRouted(true);
        Assert.False(d.Capturing);

        d.OnSnapshot(Snap(5, SessionStates.Running, 0));
        d.OnFrame(1_000, 100);
        d.OnFrame(9_000, 200);
        d.OnFrame(70_000, 300);
        d.OnFrame(400_000, 300);
        d.OnSnapshot(Snap(5, SessionStates.Running, 3));
        d.OnPumped(250);
        d.OnSnapshot(Snap(5, SessionStates.Running, 40));
        d.OnPumped(900);
        d.OnTapPress();
        d.OnTapPress();
        d.OnRouted(true);
        Assert.False(d.InputConsistent);
        d.OnRouted(false);
        d.OnRenderTimes(1_500, 0);
        d.OnSnapshot(Snap(5, SessionStates.Aborted, 40));
        d.OnFrame(500_000, 1);
        d.OnPumped(1);
        d.OnRenderTimes(1, 1);

        Assert.False(d.Capturing);
        Assert.Equal(3, d.Frames.IntervalUs.Count);
        Assert.Equal((2L, 1L), (d.Frames.Stalls, d.Frames.LongStalls));
        Assert.Equal((2L, 1_150L), (d.Pumps.DurationUs.Count, d.Pumps.DurationUs.Sum));
        Assert.Equal(new long[] { 0, 0, 0, 1 }, d.Pumps.TicksPerPump.Take(4));
        Assert.Equal(1, d.Pumps.TicksPerPump[PumpStats.MaxTrackedTicks + 1]);
        Assert.Equal(37, d.Pumps.MaxTicks);
        Assert.Equal((2L, 1L, 1L, true), (d.TapPresses, d.RouterSubmitted, d.RouterIgnoredOutsideArena, d.InputConsistent));
        Assert.Equal(1, d.RenderCpuUs.Count);
        Assert.Equal(0, d.RenderGpuUs.Count);
    }

    [Fact]
    public void A_new_round_resets_and_a_stale_terminal_snapshot_is_ignored()
    {
        RoundDiagnostics d = Make();
        d.OnSnapshot(Snap(1, SessionStates.Running, 0));
        d.OnRouted(true);
        d.OnSnapshot(Snap(2, SessionStates.Running, 0));
        d.OnSnapshot(Snap(1, SessionStates.Aborted, 10));

        Assert.True(d.Capturing);
        Assert.Equal(2, d.RoundId);
        Assert.Equal(0, d.RouterSubmitted);
        Assert.True(d.InputConsistent);
    }

    [Fact]
    public void Timing_level_has_no_recorder_or_consistency_check()
    {
        RoundDiagnostics d = Make(DiagnosticsLevel.Timing);
        Assert.Null(d.Recorder);
        Assert.Same(NullInputEvidenceSink.Instance, d.Sink);
        Assert.Null(d.InputConsistent);
    }

    [Fact]
    public void An_abort_before_the_first_display_has_a_report_and_one_pump()
    {
        var game = new Driver();
        RoundDiagnostics d = Make();
        var spy = new ProtectionSpy();
        using var protection = new ProtectionGuard(spy, Assert.Fail);
        PracticeRoundMonitoring.Attach(game.Session, protection.BeginRound, d);
        game.Start();
        game.Clock.NowMicroseconds = Driver.TimestampFor(31);
        d.Pump(game.Session);

        Assert.Equal(new[] { "countdown", "aborted" }, game.Log.Snapshots.Select(s => s.State));
        Assert.Equal(100, Assert.Single(spy.Started));
        Assert.Equal(100, d.RoundId);
        Assert.False(d.Capturing);
        DiagnosticsReport report = d.Build(game.Session.LastRound!, DateTimeOffset.UnixEpoch);
        Assert.Equal((100L, "static_click_v1", "aborted", "timingDiscontinuity"),
            (report.RoundId, report.RulesetId, report.Terminal, report.AbortReason));
        Assert.Equal(1, report.Pumps.DurationUs.Count);
        Assert.Equal(1, report.Pumps.TicksPerPump[0]);
        Assert.Empty(report.Samples!);
    }

    [Fact]
    public void Cancelling_a_countdown_starts_neither_protection_nor_capture()
    {
        var game = new Driver();
        RoundDiagnostics d = Make();
        var spy = new ProtectionSpy();
        using var protection = new ProtectionGuard(spy, Assert.Fail);
        PracticeRoundMonitoring.Attach(game.Session, protection.BeginRound, d);
        game.Start();
        game.Session.Stop(StopReason.Menu);
        d.Pump(game.Session);

        Assert.Empty(spy.Started);
        Assert.Equal(LocalPracticeSession.NoRound, d.RoundId);
        Assert.False(d.Capturing);
        Assert.Equal(0, d.Pumps.DurationUs.Count);
    }

    [Fact]
    public void Terminal_pump_advances_the_remaining_ticks_and_memory_excludes_deferred_work()
    {
        long bytes = 100;
        var d = new RoundDiagnostics(DiagnosticsLevel.Samples, () => Env, () => new MemorySnapshot(0, 0, 0, bytes, 0, 0, 0));
        var game = new Driver();
        var spy = new ProtectionSpy();
        using var protection = new ProtectionGuard(spy, Assert.Fail);
        PracticeRoundMonitoring.Attach(game.Session, protection.BeginRound, d);
        game.Start();
        for (int tick = 0; tick < 7_200; tick += 30)
        {
            game.Clock.NowMicroseconds = Driver.TimestampFor(tick);
            d.Pump(game.Session);
        }

        d.Recorder!.Record(new InputSample(InputSampleKind.Motion, 123, 960, 540));
        bytes = 200;
        game.Clock.NowMicroseconds = Driver.TimestampFor(7_200);
        d.Pump(game.Session);
        bytes = 1_000;
        d.Pump(game.Session);

        DiagnosticsReport report = d.Build(game.Session.LastRound!, DateTimeOffset.UnixEpoch);
        Assert.Equal(100, Assert.Single(spy.Started));
        Assert.Equal((100L, 200L), (report.Memory.Start.AllocatedBytesThisThread, report.Memory.End.AllocatedBytesThisThread));
        Assert.Single(report.Samples!);
        Assert.Equal(241, report.Pumps.DurationUs.Count);
        Assert.Equal(1, report.Pumps.TicksPerPump[0]);
        Assert.Equal(240, report.Pumps.TicksPerPump[30]);
    }

    [Fact]
    public void Stop_freezes_memory_without_counting_a_later_pump()
    {
        long bytes = 100;
        var d = new RoundDiagnostics(DiagnosticsLevel.Timing, () => Env, () => new MemorySnapshot(0, 0, 0, bytes, 0, 0, 0));
        var game = new Driver();
        game.Session.StateChanged += d.OnSnapshot;
        game.Start();
        game.Clock.NowMicroseconds = Driver.TimestampFor(8);
        d.Pump(game.Session);
        bytes = 140;
        game.Session.Stop(StopReason.Restart);
        bytes = 1_000;
        d.Pump(game.Session);

        DiagnosticsReport report = d.Build(game.Session.LastRound!, DateTimeOffset.UnixEpoch);
        Assert.Equal((100L, 140L), (report.Memory.Start.AllocatedBytesThisThread, report.Memory.End.AllocatedBytesThisThread));
        Assert.Equal(1, report.Pumps.DurationUs.Count);
        Assert.Equal(1, report.Pumps.TicksPerPump[8]);
    }

    [Fact]
    public void Build_reports_a_real_round_from_the_adapter()
    {
        CompletedRound round = Driver.Play(roundId: 77, hits: 2, misses: 1);
        RoundDiagnostics d = Make();
        d.OnSnapshot(Snap(77, SessionStates.Running, 0));
        d.Recorder!.Record(new InputSample(InputSampleKind.Press, 123_456_789, 960.5f, 540.25f));
        d.Shots.OnSubmitted(0, 1_000, 10);
        d.Shots.OnResolved(new ShotOutcomeDto { RoundId = 77, Sequence = 0, AcceptedTick = 11, Status = ShotStatuses.Hit, Reason = null, TargetId = 0, Hits = 1, Misses = 0 }, 2_000);

        DiagnosticsReport report = d.Build(round, new DateTimeOffset(2026, 11, 22, 1, 2, 3, TimeSpan.Zero));

        Assert.Equal((77L, "static_click_v1", "completed", (string?)null), (report.RoundId, report.RulesetId, report.Terminal, report.AbortReason));
        Assert.Equal(round.Result.RulesHash, report.RulesHash);
        Assert.Equal("2026-11-22T01:02:03.0000000Z", report.RecordedAtUtc);
        Assert.Equal(Env, report.Environment);
        Assert.Equal((1, 1, 0, 1), (report.Shots.Submitted, report.Shots.Resolved, report.Shots.Unresolved, report.Shots.AwaitingPostDraw));
        Assert.Equal(1, report.Shots.PresentedLagTicks.Max);
        Assert.Equal(1, report.Input.Stored);
        Assert.Equal(1, report.Input.Press!.Total);
        Assert.Equal(new[] { 1.0, 123_456_789, 960.5, 540.25 }, report.Samples!.Single());
        Assert.Equal(4_096, report.Memory.Start.EngineStaticBytes);
        Assert.Null(report.Render);
    }

    [Fact]
    public void Ranked_timings_reject_samples_and_cannot_relabel_another_round()
    {
        var ranked = RankedSessionDriver.InRound();
        using var connection = ranked.Connection;
        using var session = ranked.Session;
        var d = Make(DiagnosticsLevel.Timing);
        var samples = Make(DiagnosticsLevel.Samples);
        session.StateChanged += d.OnSnapshot;
        session.StateChanged += samples.OnSnapshot;
        ranked.WithShownTarget(targetId: 44, roundTick: 7190);
        d.OnFrame(ranked.UsAtClock(0), 3);
        d.OnFrame(ranked.UsAtClock(1), 4);
        ranked.Deliver(RankedSessionDriver.Ended(), ranked.UsAtClock(10));
        ranked.PumpAtClock(11);

        var result = Assert.Single(ranked.Log.Results);
        Assert.Equal((PayloadLimits.RankedOrigin, RankedSessionDriver.RoundId, RankedSessionDriver.RulesHash),
            (result.Origin, result.RoundId, result.RulesHash));
        var report = d.BuildRankedTiming(result, DateTimeOffset.UnixEpoch);
        Assert.Equal((result.RoundId, RulesetCatalog.ChaosClickV1Id, result.RulesHash, RankedTerminals.Completed),
            (report.RoundId, report.RulesetId, report.RulesHash, report.Terminal));
        Assert.Equal("timing", report.Environment.Diagnostics);
        Assert.Equal(1, report.Frames.IntervalUs.Count);
        Assert.Null(report.Samples);
        Assert.Throws<InvalidOperationException>(() => d.BuildRankedTiming(result with { RoundId = 9 }, DateTimeOffset.UnixEpoch));
        Assert.Equal(result.RoundId, samples.RoundId);
        Assert.Throws<InvalidOperationException>(() => samples.BuildRankedTiming(result, DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void Build_without_a_captured_round_still_reports()
    {
        DiagnosticsReport report = Make(DiagnosticsLevel.Timing).Build(Driver.Play(roundId: 3, stop: StopReason.Menu), DateTimeOffset.UnixEpoch);
        Assert.Equal(("aborted", "menu"), (report.Terminal, report.AbortReason));
        Assert.Null(report.Samples);
        Assert.Null(report.Input.Motion);
        Assert.Null(report.Input.TapPresses);
    }

    private sealed class ProtectionSpy : IProtectionSession
    {
        public List<long> Started { get; } = new();
        public ProtectionStatus Status => UnprotectedSession.UnprotectedStatus;
        public void Initialize() { }
        public void BeginRound(long roundId) => Started.Add(roundId);
        public void EndRound(long roundId) { }
        public void Dispose() { }
    }
}

public class DiagnosticsSerializationTests
{
    private static DiagnosticsReport Report(int samples)
    {
        var d = new RoundDiagnostics(DiagnosticsLevel.Samples, () => new DiagnosticsEnvironment("release", "4.7.2", "10.0.14", "Windows", "cpu", "gpu", "vendor", "opengl3", "Enabled", 0, 240, "Fullscreen", "2560x1600", 1.5, "samples", "default", 150, "ring", true, null), () => MemorySnapshot.Capture(1));
        d.OnSnapshot(new SessionSnapshot { RoundId = 9, State = SessionStates.Running, Tick = 0, SnapshotId = 1, RulesHash = new string('b', 64), Targets = Array.Empty<VisibleTargetDto>(), Hits = 0, Misses = 0, Expired = 0 });
        for (int i = 0; i < samples; i++)
        {
            d.Recorder!.Record(new InputSample((InputSampleKind)(i % 3), 1_000_000_000_000L + (i * 977L), 1919.996f - (i % 1920), -12.5f + (i % 1080)));
        }

        for (int i = 0; i < 2_000; i++)
        {
            d.OnFrame(i * 4_167L + (i % 7 * 131), 900 + (i % 400));
        }

        d.OnRenderTimes(1_200, 800);
        return d.Build(Driver.Play(roundId: 9), DateTimeOffset.UnixEpoch);
    }

    [Fact]
    public void Round_trips_and_writes_lf_only()
    {
        DiagnosticsReport report = Report(100);
        byte[] bytes = DiagnosticsSerializer.Serialize(report);
        DiagnosticsReport back = DiagnosticsSerializer.Parse(bytes);

        Assert.DoesNotContain((byte)'\r', bytes);
        Assert.Equal(2, report.SchemaVersion);
        Assert.Equal(report.Environment, back.Environment);
        Assert.Equal((150, "ring", true), (back.Environment.SensitivityHundredths, back.Environment.CursorLook, back.Environment.CursorTrail));
        Assert.Equal(report.Frames.IntervalUs.P99, back.Frames.IntervalUs.P99);
        Assert.Equal(report.Samples!.Count, back.Samples!.Count);
        Assert.Equal(report.Samples[42], back.Samples[42]);
        Assert.NotNull(back.Render);
        Assert.Equal(DiagnosticsSerializer.Serialize(back), bytes);
    }

    [Fact]
    public void Timing_report_without_samples_preserves_null_and_rejects_duplicate_properties()
    {
        byte[] bytes = DiagnosticsSerializer.Serialize(Report(0) with { Samples = null, Render = null });
        DiagnosticsReport decoded = DiagnosticsSerializer.Parse(bytes);
        Assert.Null(decoded.Samples);
        Assert.Equal(bytes, DiagnosticsSerializer.Serialize(decoded));
        string duplicate = Encoding.UTF8.GetString(bytes).Insert(1, "\"schemaVersion\":2,");
        Assert.Throws<InvalidDataException>(() => DiagnosticsSerializer.Parse(Encoding.UTF8.GetBytes(duplicate)));
    }

    [Fact]
    public void A_full_sample_buffer_stays_under_the_size_limit()
    {
        byte[] bytes = DiagnosticsSerializer.Serialize(Report(BoundedInputRecorder.DefaultCapacity));
        Assert.InRange(bytes.Length, 1, DiagnosticsSerializer.MaxBytes / 2);
    }

    [Theory]
    [InlineData("{\"schemaVersion\": 2, \"surprise\": 1}")]
    [InlineData("[1,2]")]
    [InlineData("null")]
    [InlineData("{")]
    public void Rejects_anything_but_a_strict_v2_report(string json) =>
        Assert.Throws<InvalidDataException>(() => DiagnosticsSerializer.Parse(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void Rejects_the_v1_environment_before_requiring_v2_cursor_settings()
    {
        // The v1 writer (5453298) predates all three cursor fields.
        JsonObject document = JsonNode.Parse(DiagnosticsSerializer.Serialize(Report(1)))!.AsObject();
        JsonObject environment = document["environment"]!.AsObject();
        Assert.True(environment.Remove("sensitivityHundredths"));
        Assert.True(environment.Remove("cursorLook"));
        Assert.True(environment.Remove("cursorTrail"));
        Assert.Throws<InvalidDataException>(() => DiagnosticsSerializer.Parse(Encoding.UTF8.GetBytes(document.ToJsonString())));

        // A version can follow the rest of the document.
        Assert.True(document.Remove("schemaVersion"));
        document["schemaVersion"] = 1;
        byte[] v1 = Encoding.UTF8.GetBytes(document.ToJsonString());
        Assert.Equal("schemaVersion 1 is not supported", Assert.Throws<InvalidDataException>(() => DiagnosticsSerializer.Parse(v1)).Message);
    }

    [Fact]
    public void Rejects_oversized_input_before_reading_json() =>
        Assert.Contains("8 MiB", Assert.Throws<InvalidDataException>(() => DiagnosticsSerializer.Parse(new byte[DiagnosticsSerializer.MaxBytes + 1])).Message, StringComparison.Ordinal);

    [Fact]
    public void Archive_names_files_by_time_and_round_and_keeps_the_newest_20()
    {
        var files = new MemoryFileStore();
        var archive = new DiagnosticsArchive(files, "data");
        DiagnosticsReport report = Report(1);
        var at = new DateTimeOffset(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);
        for (int i = 0; i < 22; i++)
        {
            Assert.True(archive.Save(report with { RoundId = i }, at.AddSeconds(i)).Saved);
        }

        var kept = files.Files.Keys.Where(k => k.StartsWith(Path.Combine("data", "diagnostics"), StringComparison.Ordinal)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.Equal(DiagnosticsArchive.MaxFiles, kept.Count);
        Assert.Equal(Path.Combine("data", "diagnostics", "20261122T100002000Z-2.json"), kept[0]);
        Assert.DoesNotContain(kept, k => k.EndsWith(".tmp", StringComparison.Ordinal));
        Assert.Equal(Path.Combine("data", "diagnostics"), archive.Directory);
    }

    [Fact]
    public void Archive_failures_are_reported_and_the_temp_file_is_removed()
    {
        var files = new MemoryFileStore { Fault = (op, _) => op == "move" ? new IOException("disk full") : null };
        SaveResult result = new DiagnosticsArchive(files, "data").Save(Report(1), DateTimeOffset.UnixEpoch);

        Assert.False(result.Saved);
        Assert.Equal("disk full", result.Error);
        Assert.Empty(files.Files);
    }

    [Fact]
    public void Archive_survives_a_failing_cleanup()
    {
        var files = new MemoryFileStore
        {
            Fault = (op, _) => op switch
            {
                "move" => new UnauthorizedAccessException("move failed"),
                "delete" => new UnauthorizedAccessException("cleanup failed"),
                _ => null,
            },
        };

        SaveResult result = new DiagnosticsArchive(files, "data").Save(Report(1), DateTimeOffset.UnixEpoch);

        Assert.False(result.Saved);
        Assert.Equal("move failed", result.Error);
        Assert.Contains("delete 19700101T000000000Z-9.json.tmp", files.Operations);
    }
}
