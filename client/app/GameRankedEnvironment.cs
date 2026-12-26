using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.ClientCore.Channel;
using PrecisionArena.ClientCore.Steam;

namespace PrecisionArena.Client;

/// <summary>Capture Godot paths on the main thread. Only the coordinator's sign-in worker uses the adapters.</summary>
internal sealed class GameRankedEnvironment(PackageTrust? package = null) : IRankedEnvironment
{
    private readonly string _executableDirectory = OS.GetExecutablePath().GetBaseDir();
#if TOOLS
    private readonly string? _editorCertificateDirectory = OS.HasFeature("editor")
        ? ProjectSettings.GlobalizePath("res://../artifacts/dev-certificate")
        : null;
#else
    private const string? _editorCertificateDirectory = null;
#endif

    public RankedConfig ReadConfig()
    {
        var config = RankedConfig.Read(_executableDirectory, _editorCertificateDirectory);
        package?.RequireEndpoint(config);
        return config;
    }

    public IRankedIdentity StartIdentity() => SteamworksIdentity.StartRanked();

    public IRankedTransport CreateTransport(ISessionClock clock) => new ChannelRankedTransport(clock);
}
