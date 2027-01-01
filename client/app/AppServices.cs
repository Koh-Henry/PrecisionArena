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
    private readonly DiagnosticsArchive _diagnosticsArchive;

    public AppServices(ISessionClock clock, ISessionEntropy entropy, string dataDirectory, LaunchOptions options, IProtectionSession protection, Func<DateTimeOffset>? utcNow = null)
    {
        Clock = clock;
        _entropy = entropy;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        DataDirectory = dataDirectory;
        Options = options;
        var files = new PhysicalFileStore();
        _settings = new SettingsStore(dataDirectory);
        (Settings, string? settingsMessage) = _settings.Load();
        HistoryStore = new HistoryStore(files, dataDirectory, _utcNow);
        HistoryLoadResult loaded = HistoryStore.Load();
        Recorder = new PracticeRecorder(loaded.History, HistoryStore, new ReplayArchive(files, dataDirectory));
        CustomCursor = new CustomCursorImage(dataDirectory);
        CursorLooks.Init(CustomCursor);
        string? imageError = CustomCursor.Load();
        string? customMessage = Settings.CursorLook == CursorLooks.CustomId && CustomCursor.Texture is null
            ? $"Custom cursor image unavailable. {imageError ?? "The file is missing."} Clean ring is used."
            : null;
        string joined = string.Join(" ", new[] { settingsMessage, loaded.Message, customMessage }.Where(m => m is not null));
        StartupMessage = joined.Length == 0 ? null : joined;
#if PA_COST
        var start = CostStudy.Measure("init");
#endif
        Protection = new ProtectionGuard(protection, GD.PushWarning);
        Protection.Initialize();
#if PA_COST
        start.Dispose();
        CostStudy.Track(protection);
#endif
        _diagnosticsArchive = new DiagnosticsArchive(files, dataDirectory);
        Diagnostics = options.Diagnostics == DiagnosticsLevel.Off
            ? null
            : new RoundDiagnostics(options.Diagnostics, () => DiagnosticsProbe.Environment(Options, Settings, StartupMs), DiagnosticsProbe.Memory);
    }

    public ISessionClock Clock { get; }

    public string DataDirectory { get; }

    public LaunchOptions Options { get; }

    public HistoryStore HistoryStore { get; }

    public PracticeRecorder Recorder { get; }

    public PracticeSettings Settings { get; private set; }

    public string? StartupMessage { get; }

    /// <summary>The player's own cursor image, loaded at startup.</summary>
    public CustomCursorImage CustomCursor { get; }

    /// <summary>Raised by <see cref="UpdateSettings"/> after applying the settings, before attempting to save them.</summary>
    public event Action<PracticeSettings>? SettingsChanged;

    /// <summary>Practice never depends on it; a failure only changes its status.</summary>
    public ProtectionGuard Protection { get; }

    /// <summary>Null unless the game was launched with <c>-- --diagnostics</c>.</summary>
    public RoundDiagnostics? Diagnostics { get; }

    /// <summary>Process start to the first menu frame, set once by Main when diagnostics are on.</summary>
    public long? StartupMs { get; set; }

#if DEBUG
    public CompletedRound? LastRound { get; private set; }
#endif

    public RecordOutcome? LastRecord { get; private set; }

    public SaveResult? LastDiagnosticsSave { get; private set; }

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
#if PA_COST
        PracticeRoundMonitoring.Attach(session, roundId =>
        {
            using var timing = CostStudy.Measure("begin");
            Protection.BeginRound(roundId);
        }, Diagnostics);
#else
        PracticeRoundMonitoring.Attach(session, Protection.BeginRound, Diagnostics);
#endif
        session.Completed += _ => OnRoundEnded(session);
        return session;
    }

    public RecordOutcome? RecordFor(long roundId) => LastRecord?.Summary.RoundId == roundId ? LastRecord : null;

    /// <summary>Applies settings for this session and saves synchronously between rounds. A save failure returns a message.</summary>
    public string? UpdateSettings(PracticeSettings settings)
    {
        Settings = settings;
        Apply(settings);
        SettingsChanged?.Invoke(settings);
        return _settings.Save(settings);
    }

    private void OnRoundEnded(LocalPracticeSession session)
    {
        if (session.LastRound is not { } round)
        {
            return;
        }

        RoundsEnded++;
#if DEBUG
        LastRound = round;
#endif
        if (!round.SelfCheck.Passed)
        {
            GD.PushError($"Replay self-check failed for round {round.Result.RoundId}: {string.Join("; ", round.SelfCheck.Mismatches.Take(5))}");
        }

        // A round can end inside an input callback (R, Escape, focus loss), so the disk writes and the protection
        // EndRound run at the end of the frame instead. This call is queued before any screen's deferred switch.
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

#if PA_COST
        using (CostStudy.Measure("end"))
#endif
        Protection.EndRound(round.Result.RoundId);
        if (Diagnostics is { } diagnostics && diagnostics.RoundId == round.Result.RoundId)
        {
            LastDiagnosticsSave = _diagnosticsArchive.Save(diagnostics.Build(round, at), at);
            if (LastDiagnosticsSave.Error is { } error)
            {
                GD.PushWarning("Diagnostics not saved: " + error);
            }
            else if (LastDiagnosticsSave.Warning is { } warning)
            {
                GD.PushWarning(warning);
            }
        }
    }
}
