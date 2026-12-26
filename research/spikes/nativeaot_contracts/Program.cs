using System.Runtime.CompilerServices;
using System.Text;
using PrecisionArena.ClientCore;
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

static void Refuses<T>(Action read) where T : Exception
{
    try { read(); }
    catch (T) { return; }
    throw new InvalidDataException("Accepted invalid input");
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
Require(HistoryJson.Parse(new byte[HistoryJson.MaxBytes + 1]).Kind == HistoryParseKind.Invalid, "History size");

var h = new LatencyHistogram().Summarize();
var memory = new MemorySnapshot(0, 0, 0, 0, 0, 0, 0);
foreach (bool samples in new[] { false, true })
{
    var environment = new DiagnosticsEnvironment("release", "4.7.2", "10.0.14", "Windows", "cpu", "gpu", "vendor",
        "opengl3", "Enabled", 0, 144, "Fullscreen", "1920x1080", 1, samples ? "samples" : "timing", "default", 100, "ring", false, null);
    var report = new DiagnosticsReport(2, 1, best.RulesetId, best.RulesHash, best.Terminal, null, best.RecordedAtUtc, environment,
        new(h, h, 0, 0), new(h, [0], 0), new(0, 0, 0, 0, 0, 0, h, h, h, h),
        new(null, 0, 0, null, samples ? 1 : 0, null, null, null), new(memory, memory), null, samples ? [[1, 2, 3.25, 4]] : null);
    byte[] bytes = Exchange(samples ? "samples.json" : "timing.json", DiagnosticsSerializer.Serialize(report));
    Require(DiagnosticsSerializer.Serialize(DiagnosticsSerializer.Parse(bytes)).SequenceEqual(bytes), "report");
}
Refuses<InvalidDataException>(() => DiagnosticsSerializer.Parse(new byte[DiagnosticsSerializer.MaxBytes + 1]));

string endpoint = $$"""{"host":"127.0.0.1","port":7443,"pin":"{{new string('a', 64)}}","buildId":"fixture"}""";
Exchange("ranked_server.json", Encoding.UTF8.GetBytes(endpoint));
Require(RankedConfig.Read(output, null).BuildId == "fixture", "packaged endpoint");
Refuses<InvalidDataException>(() => RankedConfig.Parse(Encoding.UTF8.GetBytes(endpoint.Insert(1, "\"port\":1,"))));
Refuses<InvalidDataException>(() => RankedConfig.Parse(new byte[4097]));
Console.WriteLine($"{args[0]} PASS. {passed} replays, unsupported schema refused, History, diagnostics and Ranked config.");
