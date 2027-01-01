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
    /// <summary>S21: on each of the six screens the content is centred on x = 960 (the timer on 960, the countdown on (960, 540), the Settings seam on 960), every visible control lies inside 0-1920 x 0-1080, and the Settings option buttons fit their longest item.</summary>
    private IEnumerable<bool> CentringSweep()
    {
        _scenario = "S21";
        foreach (bool s in ScreenTour(CheckScreen))
        {
            yield return s;
        }
    }

    private void CheckScreen(string name)
    {
        switch (name)
        {
            case "menu":
                MainMenu menu = Screen<MainMenu>();
                CheckCentred("Menu", menu.Content);
                CheckOnScreen("Menu", menu);
                break;
            case "countdown":
                PracticeScreen countdown = Screen<PracticeScreen>();
                CheckCentred("Countdown", countdown.Hud.CountdownLabel, 960f, 540f);
                CheckOnScreen("Countdown", countdown);
                break;
            case "round":
                PracticeScreen round = Screen<PracticeScreen>();
                CheckCentred("Round", round.Hud.Timer);
                CheckOnScreen("Round", round);
                break;
            case "results":
                ResultsScreen results = Screen<ResultsScreen>();
                CheckCentred("Results", results.Panel);
                CheckOnScreen("Results", results);
                break;
            case "settings":
                SettingsScreen settings = Screen<SettingsScreen>();
                CheckSettingsLayout(settings);
                CheckOptionItemsFit("Settings", settings.Mode);
                CheckOptionItemsFit("Settings", settings.CursorLook);
                break;
            default:
                HistoryScreen history = Screen<HistoryScreen>();
                CheckCentred("History", history.Column);
                CheckOnScreen("History", history);
                break;
        }
    }

    /// <summary>S20: a full History (40 entries, 12 personal bests including custom configurations) is centred, wraps its cards, scrolls its table and keeps Back on screen; aborted rows use the AbortedText look and the filter narrows the table.</summary>
    private IEnumerable<bool> HistoryLayoutScenario()
    {
        _scenario = "S20";
        File.Delete(_main.Services.HistoryStore.MainPath);
        File.Delete(_main.Services.HistoryStore.BackupPath);
        Launch();
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        PracticeHistory history = SeedFullHistory();
        Router.ShowHistory();
        foreach (bool s in WaitFor<HistoryScreen>())
        {
            yield return s;
        }

        yield return true;
        yield return true;
        HistoryScreen screen = Screen<HistoryScreen>();
        Check(screen.RowCount == 40, $"the full history lists {screen.RowCount} rows, not 40");
        Check(screen.BestCards.GetChildCount() == 12, $"the full history shows {screen.BestCards.GetChildCount()} cards, not 12");
        CheckCentred("History", screen.Column);
        Check(screen.Column.GetGlobalRect().Size.X <= 1380.5f, $"the history column is {screen.Column.GetGlobalRect().Size.X} wide");
        CheckOnScreen("History", screen);
        Rect2 back = screen.BackButton.GetGlobalRect();
        ScrollContainer? scroll = Controls(screen).OfType<ScrollContainer>().SingleOrDefault(c => c != screen.BestScroll);
        Check(scroll is not null, "the history table has no ScrollContainer");
        Rect2 table = scroll!.GetGlobalRect();
        Check(table.End.Y <= back.Position.Y + 0.5f, "the table scroller overlaps Back");
        Check(Labels(screen).Count(l => l.ThemeTypeVariation == NeonTheme.AbortedText) == 5, "the aborted rows do not use AbortedText");
        CheckHistoryColumnsAligned(screen, scroll, "a scrolling table");
        Label abortedLabel = Labels(screen).First(l => l.ThemeTypeVariation == NeonTheme.AbortedText);
        Check(abortedLabel.Text == "Aborted: focus lost" && abortedLabel.GetThemeColor("font_color") == NeonPalette.Miss, "an aborted row is not worded or coloured as a miss");
        Check(Labels(screen).All(l => !l.HasThemeFontSizeOverride("font_size") && !l.HasThemeColorOverride("font_color")), "a history label carries a raw style override");

        screen.Filter.Select(4);
        screen.Filter.EmitSignal(OptionButton.SignalName.ItemSelected, 4);
        int chaos = history.Entries.Count(e => e.Mode == PracticeSummary.ChaosMode);
        Check(screen.RowCount == chaos && screen.RowCount < 40, $"the chaos filter lists {screen.RowCount}, expected {chaos}");
        Check(screen.BestCards.GetChildCount() == history.Bests().Count(b => b.Mode == PracticeSummary.ChaosMode), "the chaos filter leaves the wrong cards");
        yield return true;
        yield return true;
        Check(screen.RowCount <= 10, $"the chaos filter still lists {screen.RowCount} rows, too many to be a short table");
        CheckHistoryColumnsAligned(screen, scroll, "a short table");

        // 30 personal bests: the cards scroll in a capped box, so the column still fits and Back stays on screen.
        AddMoreBests(history, 12, 30);
        Router.ShowMenu();
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Router.ShowHistory();
        foreach (bool s in WaitFor<HistoryScreen>())
        {
            yield return s;
        }

        yield return true;
        yield return true;
        HistoryScreen many = Screen<HistoryScreen>();
        Check(many.BestCards.GetChildCount() == 30, $"the history shows {many.BestCards.GetChildCount()} cards, not 30");
        CheckCentred("History (30 bests)", many.Column);
        CheckOnScreen("History (30 bests)", many);
        Rect2 manyBack = many.BackButton.GetGlobalRect();
        Check(manyBack.Position.Y >= 0f && manyBack.End.Y <= 1080f, $"with 30 personal bests Back is at {manyBack}, off the 1080 high screen");
        ScrollContainer? cardScroll = many.BestScroll;
        Check(cardScroll is not null, "the personal-best cards are not inside a ScrollContainer");
        Rect2 cardBox = cardScroll!.GetGlobalRect();
        Check(cardBox.Position.Y >= 0f && cardBox.End.Y <= 1080f && cardBox.Size.Y <= 280f, $"the cards' scroller is {cardBox}, not a capped box on screen");
        CheckCentred("History (card scroller)", cardScroll);
    }

    // Keep synthetic IDs separate from FixedSessionEntropy's round sequence.
    private const long SeedRoundId = 100_000;

    private static PracticeSummary HistoryEntry(int index, int configuration, PracticeMode mode, bool aborted)
    {
        int hits = 10 + index;
        int misses = index % 7;
        SessionStartRequest request = PracticeRequests.For(mode, 20 + configuration, 60 + (20 * (configuration % 12)));
        if (!RulesetCatalog.TryResolve(request, out var rules, out var error))
        {
            throw new SmokeFailure(error.Message);
        }

        return new PracticeSummary(
            SeedRoundId + index,
            new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero).AddMinutes(index).UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            PayloadLimits.LocalPracticeOrigin,
            aborted ? PracticeSummary.Aborted : PracticeSummary.Completed,
            aborted ? "focusLoss" : null,
            null,
            request.RulesetId,
            PracticeModes.HistoryName(mode),
            Simulation.RulesetHash.Compute(rules),
            rules.RulesetVersion,
            Simulation.SimulationVersions.SimulationVersion,
            request.InputCategory,
            rules.TargetRadius,
            rules.LifetimeTicks,
            hits,
            misses,
            0,
            0,
            hits * 100,
            hits * 10_000 / (hits + misses),
            4,
            4000);
    }

    private void AddMoreBests(PracticeHistory history, int first, int last)
    {
        for (int i = first; i < last; i++)
        {
            history.Add(HistoryEntry(history.Entries.Count, i, PracticeMode.Static, false));
        }

        Check(history.Bests().Count == last, $"the history has {history.Bests().Count} bests, expected {last}");
    }

    private PracticeHistory SeedFullHistory()
    {
        PracticeHistory history = _main.Services.Recorder.History;
        Check(history.Entries.Count == 0, $"the seeded history started with {history.Entries.Count} entries");
        PracticeMode[] modes = { PracticeMode.Static, PracticeMode.Moving, PracticeMode.MovingAny, PracticeMode.Chaos };
        for (int i = 0; i < 40; i++)
        {
            history.Add(HistoryEntry(i, i % 12, modes[i % modes.Length], i >= 12 && i % 5 == 0));
        }

        if (HistoryJson.Validate(history.Entries) is { } problem)
        {
            throw new SmokeFailure(problem);
        }

        Check(_main.Services.HistoryStore.Save(history).Saved, "could not save the seeded history");
        Check(history.Bests().Count == 12, $"the seeded history has {history.Bests().Count} bests, expected 12");
        return history;
    }

    /// <summary>Every header caption is centred over the matching cell of the first row, whether or not the rows scroll.</summary>
    private void CheckHistoryColumnsAligned(HistoryScreen screen, ScrollContainer scroll, string what)
    {
        Label[] headings = Labels(screen).Where(l => l.ThemeTypeVariation == NeonTheme.TableHeaderLabel).ToArray();
        Label[] cells = Labels(scroll).Take(6).ToArray();
        Check(headings.Length == 6 && cells.Length == 6, $"{what}: found {headings.Length} headings and {cells.Length} first-row cells");
        for (int i = 0; i < 6; i++)
        {
            float shift = headings[i].GetGlobalRect().GetCenter().X - cells[i].GetGlobalRect().GetCenter().X;
            Check(Mathf.Abs(shift) <= 1f, $"{what}: heading '{headings[i].Text}' is {shift} off its column");
        }
    }

    private IEnumerable<bool> OpenSettings()
    {
        Router.ShowSettings();
        foreach (bool s in WaitFor<SettingsScreen>())
        {
            yield return s;
        }
    }

    /// <summary>Settings layout: the label/control seam and the form sit on x = 960, nothing visible leaves 0-1080 vertically, and the section headings read in order.</summary>
    private void CheckSettingsLayout(SettingsScreen settings)
    {
        Check(Mathf.Abs(settings.Seam - 960f) <= 1f, $"Settings: the seam is at x = {settings.Seam}, not 960");
        CheckCentred("Settings", settings.Form);
        CheckOnScreen("Settings", settings);

        string[] headings = Labels(settings).Where(l => l.ThemeTypeVariation == NeonTheme.SectionLabel).Select(l => l.Text).ToArray();
        Check(headings.SequenceEqual(new[] { "PRACTICE", "MOUSE & CURSOR", "DISPLAY & SOUND", "DATA" }), $"settings headings are [{string.Join(", ", headings)}]");
        Check(Labels(settings).All(l => !l.HasThemeFontSizeOverride("font_size") && !l.HasThemeColorOverride("font_color")), "a settings label carries a raw style override");
    }

    /// <summary>Every item of the option button fits unclipped: its unwrapped width in the button's font, plus the content margins and the arrow, is at most the button width.</summary>
    private static void CheckOptionItemsFit(string screen, OptionButton button)
    {
        Font font = button.GetThemeFont("font");
        int size = button.GetThemeFontSize("font_size");
        StyleBox box = button.GetThemeStylebox("normal");
        float chrome = box.GetContentMargin(Side.Left) + box.GetContentMargin(Side.Right) + button.GetThemeIcon("arrow").GetWidth();
        for (int i = 0; i < button.ItemCount; i++)
        {
            float need = font.GetStringSize(button.GetItemText(i), HorizontalAlignment.Left, -1, size).X + chrome;
            Check(need <= button.Size.X + 0.5f, $"{screen}: {button.GetPath()} item '{button.GetItemText(i)}' needs {need}, the button is {button.Size.X} wide");
        }
    }

    /// <summary>S19: the Neon theme is applied at the root, resolves the cyan buttons and Exo 2, defines every variation on its documented base, keeps every themed font size at 18 or above, and the backdrop sits first and ignores the mouse.</summary>
    private IEnumerable<bool> NeonThemeScenario()
    {
        _scenario = "S19";
        Launch();
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        // The theme is merged into the engine default, so it reaches Controls under a CanvasLayer under a plain Node too.
        var layer = new CanvasLayer();
        var button = new Button { Text = "probe" };
        layer.AddChild(button);
        Router.Current!.AddSibling(layer);
        var normal = button.GetThemeStylebox("normal") as StyleBoxFlat;
        Check(normal is not null, "a plain Button does not resolve a StyleBoxFlat normal style");
        Color border = normal!.BorderColor;
        Check(Mathf.IsEqualApprox(border.R, NeonPalette.Cyan.R, 0.01f) && Mathf.IsEqualApprox(border.G, NeonPalette.Cyan.G, 0.01f)
            && Mathf.IsEqualApprox(border.B, NeonPalette.Cyan.B, 0.01f) && Mathf.IsEqualApprox(border.A, 0.55f, 0.01f), $"the Button border is {border}, not cyan at 0.55");
        Font buttonFont = button.GetThemeFont("font");
        Check(buttonFont is FontVariation { BaseFont: FontFile body } && body.FontName.Contains("Exo"), "a plain Button does not resolve Exo 2");
        Check(button.GetThemeFontSize("font_size") == 28, "a Button under a CanvasLayer is not 28 units");

        var option = new OptionButton();
        layer.AddChild(option);
        option.AddItem("one");
        Check(option.GetThemeFontSize("font_size") == 28, "an OptionButton is not 28 units");
        Check(option.GetThemeStylebox("normal") is StyleBoxFlat { BorderColor.A: > 0.54f and < 0.56f }, "an OptionButton does not resolve the Neon normal box");
        PopupMenu popup = option.GetPopup();
        Check(popup.GetThemeStylebox("panel") is StyleBoxFlat { BorderWidthTop: 2 } && popup.GetThemeFontSize("font_size") == 24, "the OptionButton popup does not resolve the Neon PopupMenu style");

        var loose = new Label { Text = "unparented" };
        Check(loose.GetThemeFontSize("font_size") >= 18 && loose.GetThemeFont("font") is FontVariation { BaseFont: FontFile looseFont } && looseFont.FontName.Contains("Exo"), "a Label with no parent is not Exo 2 at 18 or more");
        loose.Free();

        var strip = new PanelContainer { ThemeTypeVariation = NeonTheme.StripPanel };
        layer.AddChild(strip);
        var stripBox = (StyleBoxFlat)strip.GetThemeStylebox("panel");
        Check(stripBox.ShadowSize + stripBox.ShadowOffset.Y <= 12, "the strip glow reaches past 12 units");
        layer.QueueFree();

        // The primary button is a rounded 9-slice with a glow ring: cyan on the left, magenta on the right, a clear outer corner, and a content rect unchanged by the glow.
        var primaryBox = NeonTheme.Build().GetStylebox("normal", NeonTheme.PrimaryButton) as StyleBoxTexture;
        Check(primaryBox is { Texture: not null, ExpandMarginLeft: > 0f }, "the primary button is not a StyleBoxTexture with a glow expand margin");
        Image art = primaryBox!.Texture!.GetImage();
        int mid = art.GetHeight() / 2;
        Color left = art.GetPixel(20, mid);
        Color right = art.GetPixel(43, mid);
        Check(left.B > 0.9f && left.R < 0.2f && right.R > 0.9f && right.G < 0.4f, $"the primary button does not read cyan to magenta (left {left}, right {right})");
        Check(art.GetPixel(0, 0).A < 0.05f && art.GetPixel(art.GetWidth() / 2, 0).A < 0.1f, "the primary button texture has no clear outer corner");
        Check(art.GetPixel(16, mid).A > 0.9f && art.GetPixel(6, mid).A is > 0.05f and < 0.8f, "the primary button texture has no soft glow outside its rounded body");

        Check(NeonFonts.Display(900) is FontVariation { BaseFont: FontFile display } && display.FontName.Contains("Orbitron"), "Display(900) is not Orbitron");
        Check(ReferenceEquals(NeonFonts.Display(900), NeonFonts.Display(900)), "Display(900) is not cached");

        // The variation dictionaries differ per weight, and the glyph advances really change (widths are computed headless).
        var heavy = (FontVariation)NeonFonts.Display(900);
        var medium = (FontVariation)NeonFonts.Display(500);
        long wghtTag = TextServerManager.GetPrimaryInterface().NameToTag("wght");
        Check(heavy.VariationOpentype.ContainsKey(wghtTag) && medium.VariationOpentype.ContainsKey(wghtTag), "the wght tag is missing from the variation dictionary");
        Check((float)heavy.VariationOpentype[wghtTag] > (float)medium.VariationOpentype[wghtTag], "Display(900) and Display(500) carry the wrong wght values");
        float heavyWidth = heavy.GetStringSize("PRECISION ARENA 0123", HorizontalAlignment.Left, -1, 40).X;
        float mediumWidth = medium.GetStringSize("PRECISION ARENA 0123", HorizontalAlignment.Left, -1, 40).X;
        Check(heavyWidth > mediumWidth + 1f, $"weight 900 is not wider than weight 500 ({heavyWidth} vs {mediumWidth}): the variation axis is not applied");

        Theme theme = NeonTheme.Build();
        Check(theme.GetTypeVariationBase(NeonTheme.TitleGradientLabel) == "Label" && theme.GetTypeVariationBase(NeonTheme.TitleGlow) == "Label",
            "the menu title and its glow must both use Label variations");
        foreach ((string name, string baseType) in NeonTheme.Variations)
        {
            Check(theme.GetTypeVariationBase(name) == baseType, $"variation {name} has base '{theme.GetTypeVariationBase(name)}', not '{baseType}'");
        }

        foreach (string type in theme.GetFontSizeTypeList())
        {
            foreach (string item in theme.GetFontSizeList(type))
            {
                int size = theme.GetFontSize(item, type);
                Check(size >= 18, $"{type}/{item} font size {size} is below the 18 unit floor");
            }
        }

        Node backdrop = _main.GetChild(0);
        Check(backdrop is Backdrop { MouseFilter: Control.MouseFilterEnum.Ignore }, "the backdrop is not Main's first child with MouseFilter Ignore");

        // The main menu: gradient title, primary Start, a centred column, and a long startup message that wraps inside 900 units.
        yield return true;
        MainMenu menu = Screen<MainMenu>();
        Label? title = Labels(menu).FirstOrDefault(l => l.Text == "Precision Arena" && l.ThemeTypeVariation == NeonTheme.TitleGradientLabel);
        Check(title is not null, "the menu title does not use the TitleGradientLabel variation");
        Check(title!.Material is ShaderMaterial { Shader: not null } material && ReferenceEquals(material, TitleGradient.Material()),
            "the menu title does not carry the TitleGradient shader material");
        Label? glowTitle = Labels(menu).FirstOrDefault(l => l.ThemeTypeVariation == NeonTheme.TitleGlow);
        Check(glowTitle is not null && glowTitle.Text == title.Text && glowTitle.Material is null && glowTitle.ShowBehindParent && glowTitle.GetParent() == title, "the title glow label is missing, has a material, has other text or is not drawn behind the title");
        Check(!title.HasThemeColorOverride("font_color") && !glowTitle!.HasThemeColorOverride("font_color"), "a title label carries a font colour override");
        Check(title.GetThemeConstant("shadow_outline_size") == 0 && title.GetThemeColor("font_shadow_color").A == 0f, "the gradient title label has a shadow or outline of its own");
        Check(menu.StartButton.ThemeTypeVariation == NeonTheme.PrimaryButton, "the Start button is not the PrimaryButton variation");
        CheckCentred("Menu", menu.Content);

        string longMessage = new('m', 300);
        Router.ShowMenu(longMessage);
        for (int i = 0; i < 4; i++)
        {
            yield return true;
        }

        MainMenu withMessage = Screen<MainMenu>();
        Check(withMessage.Message == longMessage && withMessage.MessageLabel is not null, "the long message menu did not appear");
        Rect2 box = withMessage.MessageLabel!.GetGlobalRect();
        CheckOnScreen("Menu", withMessage);
        Check(box.Size.X <= 900.5f, $"the long message is {box.Size.X} wide, over 900");
        CheckCentred("Menu", withMessage.MessageLabel);
        CheckCentred("Menu", withMessage.Content);

        foreach (bool s in PracticeStripChecks())
        {
            yield return s;
        }

        foreach (bool s in AbortedResultsChecks())
        {
            yield return s;
        }

        foreach (bool s in LongRecordResultsChecks())
        {
            yield return s;
        }
    }

    private static ResultsModel PersonalBestExample(SessionStartRequest request, long roundId, string? saveError = null)
    {
        if (!RulesetCatalog.TryResolve(request, out var rules, out var error))
        {
            throw new SmokeFailure(error.Message);
        }

        var stats = new Simulation.RoundResult(Simulation.RoundState.Completed, null, rules.DurationTicks,
            Hits: 24, Misses: 3, Expired: 18, Rejected: 0, Score: 2400, AccuracyBasisPoints: 8888,
            MedianAcquisitionTicks: 25, MeanAcquisitionTicksX1000: 27_500);
        SessionResultDto result = SessionMapper.Result(roundId, rules, Simulation.RulesetHash.Compute(rules), stats);
        var summary = new PracticeSummary(roundId, "2026-11-23T00:00:00Z", result.Origin, result.Terminal, null, null,
            request.RulesetId, PracticeModes.HistoryName(PracticeModes.FromTargetMode(rules.Mode)), result.RulesHash,
            result.RulesetVersion, result.SimulationVersion, request.InputCategory, rules.TargetRadius, rules.LifetimeTicks,
            result.Hits, result.Misses, result.Expired, result.Rejected, result.Score, result.AccuracyBasisPoints,
            result.MedianAcquisitionTicks, result.MeanAcquisitionTicksX1000);
        if ((PayloadLimits.Validate(result) ?? HistoryJson.Validate([summary])) is { } problem)
        {
            throw new SmokeFailure(problem);
        }

        return new ResultsModel(result, request, RulesetCatalog.ToDto(rules), new RecordOutcome(saveError is null, saveError, true, null, summary));
    }

    /// <summary>S19 (results screen): a new personal best with a long save message shows the badge and the wrapped record line, both inside the panel.</summary>
    private IEnumerable<bool> LongRecordResultsChecks()
    {
        SessionStartRequest request = PracticeRequests.For(PracticeMode.MovingAny, 64, 360);
        string message = string.Concat(Enumerable.Repeat("could not write the history file, ", 8));
        Router.ShowResults(PersonalBestExample(request, 2, message));
        foreach (bool s in WaitFor<ResultsScreen>())
        {
            yield return s;
        }

        yield return true;
        ResultsScreen results = Screen<ResultsScreen>();
        Check(message.Length >= 200, "the test message is too short");
        Label? record = Labels(results).FirstOrDefault(l => l.Text == results.RecordText);
        Label? badge = Labels(results).FirstOrDefault(l => l.ThemeTypeVariation == NeonTheme.BadgeLabel);
        Check(record is not null && record.Text.Contains(message.Trim()) && record.IsVisibleInTree(), "the record line is hidden on a new best");
        Check(badge is not null && badge.IsVisibleInTree(), "the badge is hidden on a new best");
        Rect2 panel = results.Panel.GetGlobalRect();
        Check(panel.Encloses(record!.GetGlobalRect()) && panel.Encloses(badge!.GetGlobalRect()), "the badge or record line leaves the panel");
        Check(record.AutowrapMode == TextServer.AutowrapMode.WordSmart && record.GetGlobalRect().Size.X <= 900.5f, "the long record line does not wrap at 900");
        ResultsPanelChecks(results);
    }

    /// <summary>S19 (results screen): the longest abort title wraps inside the panel and the panel stays on screen. Built from a constructed result (with big numbers), since the harness cannot stall the game clock.</summary>
    private IEnumerable<bool> AbortedResultsChecks()
    {
        SessionStartRequest request = PracticeRequests.For(PracticeMode.MovingAny, 64, 360);
        PublicRulesetDto rules = RulesetCatalog.Describe(request)!;
        var aborted = new SessionResultDto
        {
            RoundId = 1,
            Origin = "local",
            Terminal = SessionStates.Aborted,
            AbortReason = "timingDiscontinuity",
            RulesHash = string.Empty,
            RulesetVersion = 1,
            SimulationVersion = 1,
            ProtocolVersion = 1,
            Hits = 9_999,
            Misses = 12,
            Expired = 3,
            Rejected = 0,
            Score = 720_000,
            AccuracyBasisPoints = 10_000,
            MedianAcquisitionTicks = 25,
            MeanAcquisitionTicksX1000 = 27_500,
        };
        Router.ShowResults(new ResultsModel(aborted, request, rules, null));
        foreach (bool s in WaitFor<ResultsScreen>())
        {
            yield return s;
        }

        yield return true;
        ResultsScreen results = Screen<ResultsScreen>();
        const string title = "Round aborted: the game stalled for more than 250 ms";
        Label? heading = Labels(results).FirstOrDefault(l => l.Text == title);
        Check(heading is not null && heading.ThemeTypeVariation == NeonTheme.HeadingLabel, "the aborted heading is missing");
        Rect2 panel = results.Panel.GetGlobalRect();
        Rect2 text = heading!.GetGlobalRect();
        Check(panel.Encloses(text), $"the aborted heading {text} leaves the panel {panel}");
        Check(heading.AutowrapMode == TextServer.AutowrapMode.WordSmart && text.Size.X <= 900.5f, "the long aborted heading does not wrap at 900");
        ResultsPanelChecks(results);

        Router.ShowResults(new ResultsModel(aborted with { AbortReason = "focusLoss" }, request, rules, null));
        foreach (bool s in WaitFor<ResultsScreen>())
        {
            yield return s;
        }

        yield return true;
        results = Screen<ResultsScreen>();
        Label? shortHeading = Labels(results).FirstOrDefault(l => l.Text == "Round aborted: focus lost");
        Check(shortHeading is not null && shortHeading.AutowrapMode == TextServer.AutowrapMode.Off, "the short aborted heading wraps or is missing");
        Check(results.Panel.GetGlobalRect().Size.X < 1000f, $"a short-abort results panel is {results.Panel.GetGlobalRect().Size.X} wide");
        ResultsPanelChecks(results);
    }

    /// <summary>S17: the regrouped Settings screen: section order, sensitivity box, cursor options applied on leaving, the Chaos note, mouse restored on every exit path, image import messages, and a hand-edited settings.cfg.</summary>
    private IEnumerable<bool> SettingsScreenScenario()
    {
        _scenario = "S17";
        Launch();
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        foreach (bool s in OpenSettings())
        {
            yield return s;
        }

        SettingsScreen settings = Screen<SettingsScreen>();
        string[] sections = Labels(settings).Select(l => l.Text).Where(t => t is "PRACTICE" or "MOUSE & CURSOR" or "DISPLAY & SOUND" or "DATA").ToArray();
        Check(sections.SequenceEqual(new[] { "PRACTICE", "MOUSE & CURSOR", "DISPLAY & SOUND", "DATA" }), $"section labels are [{string.Join(", ", sections)}]");
        CheckSettingsLayout(settings);
        Check(settings.Mode.ItemCount == 4, "the mode dropdown does not list four modes");
        Check(settings.CursorLook.ItemCount == CursorLooks.All.Count, "the look dropdown does not list every look");
        Check(!settings.ChooseImageButton.Visible, "Choose image is visible for a built-in look");

        settings.SensitivityBox.Text = "2.346";
        settings.SensitivityBox.EmitSignal(LineEdit.SignalName.TextSubmitted, "2.346");
        Check(settings.SensitivityBox.Text == "2.35", $"the sensitivity box shows '{settings.SensitivityBox.Text}', not 2.35");
        Check(Mathf.IsEqualApprox((float)settings.Sensitivity.Value, 235f), "the sensitivity slider does not read 235");

        settings.CursorLook.Select(1);
        settings.CursorLook.EmitSignal(OptionButton.SignalName.ItemSelected, 1L);
        settings.CursorSize.Value = 64;
        settings.CursorTrail.ButtonPressed = true;

        Label chaosNote = LabelWithText(settings, "Chaos targets stay until hit") ?? throw new SmokeFailure("the Chaos note label is missing");
        Check(!chaosNote.Visible, "the Chaos note shows for a non-Chaos mode");
        settings.Mode.Select((int)PracticeMode.Chaos);
        settings.Mode.EmitSignal(OptionButton.SignalName.ItemSelected, (long)PracticeMode.Chaos);
        Check(chaosNote.Visible, "the Chaos note is hidden for Chaos");
        settings.Mode.Select((int)PracticeMode.Static);
        settings.Mode.EmitSignal(OptionButton.SignalName.ItemSelected, (long)PracticeMode.Static);
        Check(!chaosNote.Visible, "the Chaos note stays after leaving Chaos");

        Click(Ui.Centre(settings.BackButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        PracticeSettings saved = _main.Services.Settings;
        Check(saved.SensitivityHundredths == 235 && saved.CursorLook == "glow" && saved.CursorSize == 64 && saved.CursorTrail, $"settings after Back: {saved}");
        Check(_main.Pointer.AppliedLookId == "glow", $"the menu pointer look is '{_main.Pointer.AppliedLookId}', not glow");

        // The preview hides the mouse while hovered; every way out must give the pointer back.
        foreach (string exit in new[] { "escape", "back", "focus", "exit" })
        {
            foreach (bool s in OpenSettings())
            {
                yield return s;
            }

            settings = Screen<SettingsScreen>();
            settings.Preview.OnMouseEntered();
            Check(settings.Preview.HidingMouse, "hovering the preview did not hide the mouse");
            // Headless Godot does not report a mouse mode it was given, so "hidden" is asserted on the preview's own state.
            // Record the preview's state at the moment it leaves the tree, so _ExitTree's release is what is tested.
            CursorPreview preview = settings.Preview;
            bool? releasedAtExit = null;
            preview.TreeExited += () => releasedAtExit = !preview.HidingMouse;
            switch (exit)
            {
                case "escape":
                    Key(Godot.Key.Escape);
                    break;
                case "back":
                    Click(Ui.Centre(settings.BackButton));
                    break;
                case "focus":
                    settings.Preview.Notification((int)Node.NotificationApplicationFocusOut);
                    Check(!settings.Preview.HidingMouse && Input.MouseMode == Input.MouseModeEnum.Visible, "focus loss did not restore the pointer");
                    settings.Preview.OnMouseEntered();
                    Key(Godot.Key.Escape);
                    break;
                default:
                    settings.Preview.OnMouseExited();
                    Check(!settings.Preview.HidingMouse && Input.MouseMode == Input.MouseModeEnum.Visible, "leaving the preview did not restore the pointer");
                    settings.Preview.OnMouseEntered();
                    Key(Godot.Key.Escape);
                    break;
            }

            foreach (bool s in WaitFor<MainMenu>())
            {
                yield return s;
            }

            yield return true;
            Check(releasedAtExit == true, $"leaving Settings by {exit} (releasedAtExit={releasedAtExit?.ToString() ?? "never left"}) did not release the preview's hidden mouse");
            Check(Input.MouseMode == Input.MouseModeEnum.Visible, $"after leaving by {exit} the mouse mode is {Input.MouseMode}");
        }

        foreach (bool s in OpenSettings())
        {
            yield return s;
        }

        settings = Screen<SettingsScreen>();
        string temp = Path.Combine(_dataDirectory, "s17-temp");
        Directory.CreateDirectory(temp);
        try
        {
            string big = Path.Combine(temp, "big.png");
            Check(Image.CreateEmpty(600, 600, false, Image.Format.Rgba8).SavePng(big) == Error.Ok, "could not write the 600x600 test PNG");
            settings.ImportCursorImage(big);
            Check(settings.ImportMessage == "The image must be 16 to 512 pixels on each side.", $"import message is '{settings.ImportMessage}'");
            Check(LabelWithText(settings, "The image must be 16 to 512 pixels on each side.") is { Visible: true }, "the import message is not shown");
            int custom = CursorLooks.All.Select(l => l.Id).ToList().IndexOf("custom");
            settings.CursorLook.Select(custom);
            settings.CursorLook.EmitSignal(OptionButton.SignalName.ItemSelected, (long)custom);
            Check(settings.ChooseImageButton.Visible, "Choose image is hidden for the custom look");
            Check(LabelWithText(settings, "Custom images may look blurry or off at some sizes.") is { Visible: true }, "the custom image note is not shown");

            // Worst case for height: every optional note is showing at once (Chaos note, custom note, import message).
            settings.Mode.Select((int)PracticeMode.Chaos);
            settings.Mode.EmitSignal(OptionButton.SignalName.ItemSelected, (long)PracticeMode.Chaos);
            Check(LabelWithText(settings, "Chaos targets stay until hit") is { Visible: true }, "the Chaos note is hidden for Chaos");
            yield return true;
            CheckSettingsLayout(settings);

            // A hand-edited settings.cfg: out-of-range or unknown values fall back to defaults and are named.
            string bad = Path.Combine(temp, "bad");
            Directory.CreateDirectory(bad);
            File.WriteAllText(Path.Combine(bad, SettingsStore.FileName), "[mouse]\nsensitivity_hundredths=7\n\n[cursor]\nsize=37\nstyle=\"../x\"\n");
            (PracticeSettings loaded, string? message) = new SettingsStore(bad).Load();
            Check(loaded.SensitivityHundredths == 100 && loaded.CursorSize == 40 && loaded.CursorLook == "ring", $"hand-edited settings loaded as {loaded}");
            Check(message is not null && message.Contains("SensitivityHundredths") && message.Contains("CursorSize") && message.Contains("CursorLook"), $"reset message is '{message}'");

            if (OperatingSystem.IsWindows())
            {
                // A sharing violation blocks both the initial read and its recovery copy.
                var store = new SettingsStore(temp);
                var original = PracticeSettings.Defaults with { TargetRadius = 47, MasterVolumePercent = 43 };
                Check(store.Save(original) is null, "could not seed the locked settings check");
                string file = Path.Combine(temp, SettingsStore.FileName);
                byte[] bytes = File.ReadAllBytes(file);
                using (var locked = new FileStream(file, FileMode.Open, System.IO.FileAccess.ReadWrite, FileShare.None))
                {
                    var fallback = store.Load();
                    Check(fallback.Settings == PracticeSettings.Defaults && fallback.Message is not null,
                        "a locked settings file was treated as a fresh profile");
                }

                Check(store.Save(PracticeSettings.Defaults) is not null, "a later save was allowed to discard unread settings");
                Check(File.ReadAllBytes(file).SequenceEqual(bytes) && store.Load().Settings == original,
                    "the original settings were not recovered after unlocking");
                Check(store.Save(PracticeSettings.Defaults) is null, "settings stayed read-only after a successful reload");
            }
            else
            {
                GD.Print("S17 SKIP Windows file sharing check");
            }
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }

        // Text typed but never submitted must still count when Escape leaves the screen.
        settings.SensitivityBox.Text = "3.21";
        Key(Godot.Key.Escape);
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Check(_main.Services.Settings.SensitivityHundredths == 321, $"unsubmitted sensitivity text was lost on Escape: {_main.Services.Settings.SensitivityHundredths}");

        // The missing custom PNG must be explained without erasing the player's saved choice.
        Launch();
        foreach (bool step in WaitFor<MainMenu>()) yield return step;
        Check(_main.Services.Settings.CursorLook == "custom" && _main.Pointer.AppliedLookId == "ring",
            "a missing image should keep the custom setting and use the ring pointer");
        string? warning = _main.Services.StartupMessage;
        Check(warning?.Contains("Custom cursor image unavailable", StringComparison.Ordinal) == true &&
            Screen<MainMenu>().MessageLabel is { } label && label.Text == warning && label.IsVisibleInTree(),
            $"the missing cursor warning was not shown on the menu: {warning}");
        Check(_main.Services.UpdateSettings(_main.Services.Settings with { CursorLook = saved.CursorLook }) is null,
            "could not restore the built-in cursor after testing the missing image");
    }

    /// <summary>S16: a valid PNG imports and shows as the custom look and menu pointer; oversized, header-only bomb, non-PNG and over-1-MiB files are refused and leave the stored file alone; a missing stored file falls back to ring.</summary>
    private IEnumerable<bool> CustomCursorImport()
    {
        _scenario = "S16";
        CustomCursorImage custom = _main.Services.CustomCursor;
        string temp = Path.Combine(_dataDirectory, "s16-temp");
        Directory.CreateDirectory(temp);
        try
        {
            string valid = Path.Combine(temp, "valid.png");
            using Image source = Image.CreateEmpty(64, 64, false, Image.Format.Rgba8);
            source.Fill(Colors.White);
            Check(source.SavePng(valid) == Error.Ok, "could not write the 64x64 test PNG");
            Check(custom.Import(valid) is null, "a valid 64x64 PNG was refused");
            Check(File.Exists(custom.StoredPath), "the stored custom.png does not exist after import");
            Texture2D texture = custom.Texture ?? throw new SmokeFailure("no texture after import");
            Check(texture.GetSize() == new Vector2(64, 64) && custom.Image is not null, "incorrect custom texture dimensions after import");
            Check(CursorLooks.Resolve("custom").Id == "custom", "custom did not resolve to custom after import");
            foreach (bool step in DrawCursorLooks(texture)) yield return step;
            _main.Pointer.Apply(_main.Services.Settings with { CursorLook = "custom" });
            Check(_main.Pointer.AppliedLookId == "custom", "the menu pointer did not apply the custom look");
            byte[] stored = File.ReadAllBytes(custom.StoredPath);

            Image wide = Image.CreateEmpty(64, 16, false, Image.Format.Rgba8);
            wide.Fill(Colors.White);
            Image fitted = MenuPointer.FitCentered(wide, 40);
            Check(fitted.GetWidth() == 40 && fitted.GetHeight() == 40, "FitCentered did not return a square of the pointer size");
            Rect2I box = fitted.GetUsedRect();
            Check(Math.Abs(box.Size.X - 40) <= 1 && Math.Abs(box.Size.Y - 10) <= 1, $"FitCentered bounding box is {box.Size}, not 40x10");
            Check(Math.Abs(box.Position.X + box.Size.X / 2 - 20) <= 1 && Math.Abs(box.Position.Y + box.Size.Y / 2 - 20) <= 1, "FitCentered did not centre the image");

            string big = Path.Combine(temp, "big.png");
            Check(Image.CreateEmpty(600, 600, false, Image.Format.Rgba8).SavePng(big) == Error.Ok, "could not write the 600x600 test PNG");
            Check(custom.Import(big) == "The image must be 16 to 512 pixels on each side.", "600x600 was not refused with the size message");

            string bomb = Path.Combine(temp, "bomb.png");
            byte[] header = new byte[33];
            new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0x4E, 0x20, 0, 0, 0x4E, 0x20 }.CopyTo(header, 0);
            File.WriteAllBytes(bomb, header);
            Check(custom.Import(bomb) == "The image must be 16 to 512 pixels on each side.", "the 20000x20000 header-only file was not refused from its header");

            string text = Path.Combine(temp, "text.png");
            File.WriteAllBytes(text, System.Text.Encoding.UTF8.GetBytes("this is not a png file at all, just text"));
            Check(custom.Import(text) == "The file is not a PNG image.", "non-PNG bytes were not refused");

            string huge = Path.Combine(temp, "huge.png");
            File.WriteAllBytes(huge, new byte[1_048_577]);
            Check(custom.Import(huge) == "The image is larger than 1 MiB.", "a file over 1 MiB was not refused");

            foreach (string odd in new[] { Path.Combine(temp, "bad\0name.png"), Path.Combine(temp, "bad|name.png"), new string('x', 400) + ".png" })
            {
                string? oddMessage = null;
                try
                {
                    oddMessage = custom.Import(odd);
                }
                catch (Exception ex)
                {
                    throw new SmokeFailure($"Import threw {ex.GetType().Name} for an odd path");
                }

                Check(oddMessage is not null, "an odd path was accepted");
            }

            Check(File.ReadAllBytes(custom.StoredPath).SequenceEqual(stored), "a refused import changed the stored file");
            Check(!File.Exists(custom.StoredPath + ".tmp"), "a temp file was left behind");

            File.Delete(custom.StoredPath);
            Check(custom.Load() is null, "Load reported a problem when no file exists");
            Check(CursorLooks.Resolve("custom").Id == "ring", "custom did not fall back to ring without a stored file");
            _main.Pointer.Apply(_main.Services.Settings with { CursorLook = "custom" });
            Check(_main.Pointer.AppliedLookId == "ring", "the menu pointer did not fall back to ring");
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }

        yield return true;
    }

    /// <summary>S15: exercise the ordered look registry before import, including the missing-image fallback.</summary>
    private IEnumerable<bool> CursorLookDrawing()
    {
        _scenario = "S15";
        Check(CursorLooks.All.Select(l => l.Id).SequenceEqual(new[] { "ring", "glow", "accent", "custom" }), "look ids are not ring, glow, accent, custom");
        Check(CursorLooks.All.Select(l => l.DisplayName).SequenceEqual(new[] { "Clean ring", "Soft glow", "Accent ring", "Custom image" }), "look display names differ");
        Check(CursorLooks.Resolve("nope").Id == "ring", "an unknown look id did not resolve to ring");
        Check(CursorLooks.Resolve("custom").Id == "ring", "custom did not fall back to ring before import");
        foreach (bool step in DrawCursorLooks(null)) yield return step;
    }

    private IEnumerable<bool> DrawCursorLooks(Texture2D? expectedCustom)
    {
        LookDrawProbe probe = new();
#if TOOLS
        CustomImageLook custom = CursorLooks.All.OfType<CustomImageLook>().Single();
        Texture2D? drawn = null;
        void OnDraw(CanvasItem canvas, Texture2D texture)
        {
            if (canvas == probe) drawn = texture;
        }
        custom.TextureDrawn += OnDraw;
#endif
        try
        {
            AddChild(probe);
            yield return true;
            yield return true;
            Check(probe.Failure is null, $"drawing a look threw: {probe.Failure}");
            Check(probe.Draws > 0, "the look probe never drew");
#if TOOLS
            Check(ReferenceEquals(drawn, expectedCustom), expectedCustom is null
                ? "the custom look drew a texture before import"
                : "the custom look did not draw the imported texture");
#endif
        }
        finally
        {
#if TOOLS
            custom.TextureDrawn -= OnDraw;
#endif
            probe.QueueFree();
        }
        yield return true;
    }

    /// <summary>Throwaway canvas that draws every look at several sizes and opacities and records the first exception.</summary>
    private sealed partial class LookDrawProbe : Node2D
    {
        public int Draws { get; private set; }

        public string? Failure { get; private set; }

        public override void _Draw()
        {
            try
            {
                foreach (ICursorLook look in CursorLooks.All)
                {
                    foreach (float size in new[] { 16f, 40f, 96f })
                    {
                        foreach (float opacity in new[] { 1f, 0.25f })
                        {
                            look.Draw(this, new Vector2(200, 200), size, 1f, opacity);
                        }
                    }
                }

                Draws++;
            }
            catch (Exception ex)
            {
                Failure ??= ex.ToString();
            }
        }
    }
}
