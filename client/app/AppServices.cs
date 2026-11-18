using System;
using System.Linq;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Long-lived services owned by <see cref="Main"/>. Screens get sessions from here and never see the concrete session type, the stores or replays.</summary>
public sealed class AppServices
{
    private readonly ISessionEntropy _entropy;
    private readonly SettingsStore _settings;
    private readonly Func<DateTimeOffset> _utcNow;

    public AppServices(ISessionClock clock, ISessionEntropy entropy, string dataDirectory, Func<DateTimeOffset>? utcNow = null)
    {
        Clock = clock;
        _entropy = entropy;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        DataDirectory = dataDirectory;
        var files = new PhysicalFileStore();
        _settings = new SettingsStore(dataDirectory);
        (Settings, string? settingsMessage) = _settings.Load();
        HistoryStore = new HistoryStore(files, dataDirectory, _utcNow);
        HistoryLoadResult loaded = HistoryStore.Load();
        Recorder = new PracticeRecorder(loaded.History, HistoryStore, new ReplayArchive(files, dataDirectory));
        StartupMessage = settingsMessage is null ? loaded.Message : loaded.Message is null ? settingsMessage : settingsMessage + " " + loaded.Message;
    }

    public ISessionClock Clock { get; }

    public string DataDirectory { get; }

    public HistoryStore HistoryStore { get; }

    public PracticeRecorder Recorder { get; }

    public PracticeSettings Settings { get; private set; }

    public string? StartupMessage { get; }

    /// <summary>The last round that reached Running and ended, for diagnostics and the smoke harness.</summary>
    public CompletedRound? LastRound { get; private set; }

    public RecordOutcome? LastRecord { get; private set; }

    public int RoundsEnded { get; private set; }

    public static void Apply(PracticeSettings settings)
    {
        ApplyVolume(settings);
        ApplyFullscreen(settings);
    }

    public static void ApplyVolume(PracticeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        AudioServer.SetBusMute(0, settings.MasterVolumePercent == 0);
        AudioServer.SetBusVolumeDb(0, Mathf.LinearToDb(Math.Max(settings.MasterVolumePercent, 1) / 100f));
    }

    /// <summary>Switches only when fullscreen-ness differs, so a maximized or minimized window is left as it is.</summary>
    public static void ApplyFullscreen(PracticeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        bool fullscreen = DisplayServer.WindowGetMode() is DisplayServer.WindowMode.Fullscreen or DisplayServer.WindowMode.ExclusiveFullscreen;
        if (fullscreen != settings.Fullscreen)
        {
            DisplayServer.WindowSetMode(settings.Fullscreen ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed);
        }
    }

    /// <summary>Creates a session and subscribes first, so the deferred record is queued before any screen's deferred switch.</summary>
    public ISessionClient CreateSession()
    {
        var session = new LocalPracticeSession(Clock, _entropy);
        session.Completed += _ => OnRoundEnded(session);
        return session;
    }

    public RecordOutcome? RecordFor(long roundId) => LastRecord?.Summary.RoundId == roundId ? LastRecord : null;

    /// <summary>Applies and saves settings; null on success, otherwise a message.</summary>
    public string? UpdateSettings(PracticeSettings settings)
    {
        Settings = settings;
        Apply(settings);
        return _settings.Save(settings);
    }

    private void OnRoundEnded(LocalPracticeSession session)
    {
        if (session.LastRound is not { } round)
        {
            return;
        }

        RoundsEnded++;
        LastRound = round;
        if (!round.SelfCheck.Passed)
        {
            GD.PushError($"Replay self-check failed for round {round.Result.RoundId}: {string.Join("; ", round.SelfCheck.Mismatches.Take(5))}");
        }

        // A round can end inside an input callback (R, Escape, focus loss), so the disk writes run at the end of the
        // frame instead. This call is queued before any screen's deferred switch, so results always find the record.
        DateTimeOffset at = _utcNow();
        bool saveReplay = Settings.SaveReplays;
        Callable.From(() => Record(round, at, saveReplay)).CallDeferred();
    }

    private void Record(CompletedRound round, DateTimeOffset at, bool saveReplay)
    {
        LastRecord = Recorder.Record(round, at, saveReplay);
        if (LastRecord.Message is { } message)
        {
            GD.PushWarning(message);
        }
    }
}
