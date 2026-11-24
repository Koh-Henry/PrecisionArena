using System.Globalization;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Engine and display facts for diagnostics reports, read at round start (never in the input path).</summary>
public static class DiagnosticsProbe
{
    public static DiagnosticsEnvironment Environment(LaunchOptions options, PracticeSettings settings, long? startupMs)
    {
        Vector2I size = DisplayServer.WindowGetSize();
        return new DiagnosticsEnvironment(
            OS.HasFeature("editor") ? "editor" : OS.IsDebugBuild() ? "debug" : "release",
            Engine.GetVersionInfo()["string"].AsString(),
            System.Environment.Version.ToString(),
            $"{OS.GetName()} {OS.GetVersion()}",
            OS.GetProcessorName(),
            RenderingServer.GetVideoAdapterName(),
            RenderingServer.GetVideoAdapterVendor(),
            RenderingServer.GetCurrentRenderingDriverName(),
            DisplayServer.WindowGetVsyncMode().ToString(),
            Engine.MaxFps,
            DisplayServer.ScreenGetRefreshRate(),
            DisplayServer.WindowGetMode().ToString(),
            string.Create(CultureInfo.InvariantCulture, $"{size.X}x{size.Y}"),
            DisplayServer.ScreenGetScale(),
            options.Diagnostics.ToString().ToLowerInvariant(),
            options.Accumulation == InputAccumulation.OffDuringRounds ? "off-during-rounds" : "default",
            settings.SensitivityHundredths,
            settings.CursorLook,
            settings.CursorTrail,
            startupMs);
    }

    public static MemorySnapshot Memory() => MemorySnapshot.Capture((long)OS.GetStaticMemoryUsage());
}
