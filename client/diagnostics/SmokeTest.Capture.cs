using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

public partial class SmokeTest
{
    /// <summary>Capture mode (--ui-capture=dir): render both practice and offline ranked tours in a real window.</summary>
    private IEnumerable<bool> CaptureScript(string directory)
    {
        _scenario = "capture";
        Directory.CreateDirectory(directory);
        void Save(string name)
        {
            using Image image = GetViewport().GetTexture().GetImage();
            Error saved = image.SavePng(Path.Combine(directory, name + ".png"));
            Check(saved == Error.Ok, $"could not save {name}.png ({saved})");
        }

        foreach (bool step in ScreenTour(Save)) yield return step;
        foreach (bool step in RankedEndToEnd(Save)) yield return step;
        // Release the windowed harness's hardware cursor while the renderer can still free its texture.
        Input.SetCustomMouseCursor(null);
        yield return true;
    }

    /// <summary>Visits menu, countdown, a running round (with a target), results, settings and a full History, in that order, and calls visit(name) three frames after each appears.</summary>
    private IEnumerable<bool> ScreenTour(Action<string> visit)
    {
        Launch();
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        if (_main.Services.Recorder.History.Entries.Count == 0)
        {
            SeedFullHistory();
        }

        foreach (bool s in Frames(3))
        {
            yield return s;
        }

        visit("menu");

        SessionStartRequest request = PracticeRequests.For(PracticeMode.MovingAny, 64, 360);
        Router.ShowPractice(request);
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        PracticeScreen practice = Screen<PracticeScreen>();
        // Keep the captured cursor off the countdown digit regardless of the initial desktop position.
        practice.Pointer.Place(new Vector2(760, 620));
        foreach (bool s in Frames(3))
        {
            yield return s;
        }

        Check(practice.LastSnapshot?.State == SessionStates.Countdown, "the tour's practice screen is not counting down");
        visit("countdown");

        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running && practice.LastSnapshot.Tick > 120 && practice.LastSnapshot.Targets.Count == 1, "a running round with a target"))
        {
            yield return s;
        }

        foreach (bool s in Frames(3))
        {
            yield return s;
        }

        visit("round");

        PublicRulesetDto rules = RulesetCatalog.Describe(request)!;
        var result = new SessionResultDto
        {
            RoundId = 3,
            Origin = "local",
            Terminal = SessionStates.Completed,
            AbortReason = null,
            RulesHash = string.Empty,
            RulesetVersion = 1,
            SimulationVersion = 1,
            ProtocolVersion = 1,
            Hits = 24,
            Misses = 3,
            Expired = 33,
            Rejected = 0,
            Score = 2400,
            AccuracyBasisPoints = 8889,
            MedianAcquisitionTicks = 25,
            MeanAcquisitionTicksX1000 = 27_500,
        };
        var summary = new PracticeSummary(3, "2026-11-23T00:00:00Z", "local", PracticeSummary.Completed, null, null, "custom", "Moving", string.Empty, 1, 1, "mouse", 64, 360, 24, 3, 33, 0, 2400, 8889, 25, 27_500);
        Router.ShowResults(new ResultsModel(result, request, rules, new RecordOutcome(true, null, true, null, summary)));
        foreach (bool s in WaitFor<ResultsScreen>())
        {
            yield return s;
        }

        foreach (bool s in Frames(3))
        {
            yield return s;
        }

        visit("results");

        Router.ShowSettings();
        foreach (bool s in WaitFor<SettingsScreen>())
        {
            yield return s;
        }

        foreach (bool s in Frames(3))
        {
            yield return s;
        }

        visit("settings");

        Router.ShowHistory();
        foreach (bool s in WaitFor<HistoryScreen>())
        {
            yield return s;
        }

        foreach (bool s in Frames(3))
        {
            yield return s;
        }

        visit("history");
    }
}
