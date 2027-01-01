using System.Runtime.CompilerServices;
using System.Text;
using PrecisionArena.ClientCore;
using PrecisionArena.DevTools;
using PrecisionArena.Simulation;

// Each invocation writes a fresh corpus and reads the preceding runtime's bytes.
if (args.Length != 4 || (RuntimeFeature.IsDynamicCodeSupported ? "ordinary" : "nativeaot") != args[0])
    throw new ArgumentException("Expected ordinary|nativeaot <golden_rounds> <previous or -> <new directory>");

string previous = args[2];
string output = args[3];
if (Directory.Exists(output)) throw new IOException("Choose a new output directory.");
Directory.CreateDirectory(output);

static void Require(bool ok, string name)
{
    if (!ok) throw new InvalidDataException(name);
}

byte[] Exchange(string name, byte[] generated)
{
    File.WriteAllBytes(Path.Combine(output, name), generated);
    byte[] bytes = previous == "-" ? generated : File.ReadAllBytes(Path.Combine(previous, name));
    Require(generated.SequenceEqual(bytes), name);
    return bytes;
}

static void Refuses<T>(Action read, string? message = null) where T : Exception
{
    try { read(); }
    catch (T ex) when (message is null || ex.Message == message) { return; }
    throw new InvalidDataException($"Accepted invalid input. Expected {message ?? typeof(T).Name}");
}

// Keep the JSON valid on both sides of each documented byte limit.
static byte[] Padded(byte[] json, int length)
{
    var padded = new byte[length];
    json.CopyTo(padded, 0);
    padded.AsSpan(json.Length).Fill((byte)' ');
    return padded;
}

int passed = 0, unsupported = 0;
foreach (string file in Directory.GetFiles(args[1], "*.json"))
{
    var replay = ReplaySerializer.Deserialize(File.ReadAllBytes(file));
    byte[] json = Exchange(Path.GetFileName(file), Encoding.UTF8.GetBytes(ReplaySerializer.Serialize(replay)));
    var decoded = ReplaySerializer.Deserialize(json);
    if (Path.GetFileName(file) == "unsupported_schema.json")
    {
        Refuses<UnsupportedReplayException>(() => ReplayRunner.Run(decoded));
        unsupported++;
        continue;
    }
    Require(ReplayRunner.Run(decoded).Passed, Path.GetFileName(file));
    passed++;
}
Require(passed == 12 && unsupported == 1, "fixture count");
Refuses<InvalidReplayException>(() => ReplaySerializer.Deserialize(new byte[ReplaySerializer.MaxBytes + 1]));

var best = new PracticeSummary(1, "2026-01-01T00:00:00Z", "LocalPractice", "completed", null, null,
    "static_click_v1", "static", RulesetHash.Compute(Ruleset.StaticClickV1), 1, 1, "mouse", 32, 120, 3, 0, 0, 0, 300, 10000, 10, 10000);
var history = new PracticeHistory([best]);
var store = new HistoryStore(new PhysicalFileStore(), output);
Require(store.Save(history).Saved, "save");
var v2 = File.ReadAllBytes(store.MainPath);
if (previous != "-")
{
    var loaded = new HistoryStore(new PhysicalFileStore(), previous).Load();
    Require(loaded.Status == HistoryLoadStatus.Loaded && loaded.History.BestFor(BestKey.Of(best)) == best, "reopen");
    Require(File.ReadAllBytes(Path.Combine(previous, HistoryStore.FileName)).SequenceEqual(v2), "History bytes");
}
var v1 = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(v2).Replace("\"schemaVersion\": 2", "\"schemaVersion\": 1"));
Require(HistoryJson.Parse(v1).Summaries.Single() == best, "legacy History");
Require(HistoryJson.Parse("""{"schemaVersion":3}"""u8.ToArray()).Kind == HistoryParseKind.NewerSchema, "future History");
const int historyLimit = 2 * 1024 * 1024;
var atLimit = HistoryJson.Parse(Padded(v2, historyLimit));
Require(atLimit.Kind == HistoryParseKind.Valid && atLimit.Summaries.Single() == best, "History at 2 MiB");
Require(HistoryJson.Parse(Padded(v2, historyLimit + 1)) is { Kind: HistoryParseKind.Invalid, Error: "the file is larger than 2 MiB" },
    "History over 2 MiB");

var h = new LatencyHistogram().Summarize();
var pumps = new PumpStats();
pumps.OnPump(durationUs: 35, ticksAdvanced: 2);
var memory = new MemorySnapshot(0, 0, 0, 0, 0, 0, 0);
string baseline = Path.Combine(output, "baseline");
foreach (bool samples in new[] { false, true })
{
    var environment = new DiagnosticsEnvironment("release", "4.7.2", "10.0.14", "Windows", "cpu", "gpu", "vendor",
        "opengl3", "Enabled", 0, 144, "Fullscreen", "1920x1080", 1, samples ? "samples" : "timing", "default", 100, "ring", false, null);
    var report = new DiagnosticsReport(2, 1, best.RulesetId, best.RulesHash, best.Terminal, null, best.RecordedAtUtc, environment,
        new(h, h, 0, 0), new(pumps.DurationUs.Summarize(), pumps.TicksPerPump, pumps.MaxTicks),
        new(0, 0, 0, 0, 0, 0, h, h, h, h),
        new(null, 0, 0, null, samples ? 1 : 0, null, null, null), new(memory, memory), null, samples ? [[1, 2, 3.25, 4]] : null);
    byte[] bytes = Exchange(environment.Diagnostics + ".json", DiagnosticsSerializer.Serialize(report));
    Require(DiagnosticsSerializer.Serialize(DiagnosticsSerializer.Parse(bytes)).SequenceEqual(bytes), "report");

    // DevTools reads one subfolder per configuration. Stage the exchanged bytes without reserializing.
    var folder = Directory.CreateDirectory(Path.Combine(baseline, environment.Diagnostics));
    File.WriteAllBytes(Path.Combine(folder.FullName, "report.json"), bytes);
    const int reportLimit = 8 * 1024 * 1024;
    Require(DiagnosticsSerializer.Parse(Padded(bytes, reportLimit)).Environment.Diagnostics == environment.Diagnostics,
        "report at 8 MiB");
    Refuses<InvalidDataException>(() => DiagnosticsSerializer.Parse(Padded(bytes, reportLimit + 1)), "the report is larger than 8 MiB");
}
Require(BaselineReport.Build(baseline).Split('\n').Count(line => line == "| Pumps by ticks advanced | 2:1 |") == 2,
    "DevTools must report the two-tick pump for both configurations");

string endpoint = $$"""{"host":"127.0.0.1","port":7443,"pin":"{{new string('a', 64)}}","buildId":"fixture"}""";
byte[] config = Exchange("ranked_server.json", Encoding.UTF8.GetBytes(endpoint));
Require(RankedConfig.Read(output, null).BuildId == "fixture", "packaged endpoint");
Refuses<InvalidDataException>(() => RankedConfig.Parse(Encoding.UTF8.GetBytes(endpoint.Insert(1, "\"port\":1,"))));
Require(RankedConfig.Parse(Padded(config, 4096)).BuildId == "fixture", "endpoint at 4096 bytes");
Refuses<InvalidDataException>(() => RankedConfig.Parse(Padded(config, 4097)), "Ranked configuration exceeds 4096 bytes.");
Console.WriteLine($"{args[0]} PASS. {passed} replays, unsupported schema refused, History, DevTools diagnostics and Ranked config.");
