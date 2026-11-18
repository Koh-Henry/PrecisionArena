using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Godot ConfigFile at &lt;data&gt;/settings.cfg, validated by <see cref="PracticeSettings.Normalize"/>. An unreadable file is copied aside and defaults are used.</summary>
public sealed class SettingsStore
{
    public const string FileName = "settings.cfg";
    private readonly string _path;

    public SettingsStore(string dataDirectory) => _path = Path.Combine(dataDirectory, FileName);

    public (PracticeSettings Settings, string? Message) Load()
    {
        if (!File.Exists(_path))
        {
            return (PracticeSettings.Defaults, null);
        }

        var config = new ConfigFile();
        Error error = config.Load(_path);
        if (error != Error.Ok)
        {
            Preserve();
            return (PracticeSettings.Defaults, $"Settings could not be read ({error}); defaults are used.");
        }

        PracticeSettings defaults = PracticeSettings.Defaults;
        var raw = new PracticeSettings(
            (PracticeMode)config.GetValue("practice", "default_mode", (int)defaults.DefaultMode).AsInt32(),
            config.GetValue("practice", "target_radius", defaults.TargetRadius).AsInt32(),
            config.GetValue("practice", "lifetime_ticks", defaults.LifetimeTicks).AsInt32(),
            config.GetValue("display", "fullscreen", defaults.Fullscreen).AsBool(),
            config.GetValue("audio", "master_volume_percent", defaults.MasterVolumePercent).AsInt32(),
            config.GetValue("practice", "save_replays", defaults.SaveReplays).AsBool());
        (PracticeSettings settings, IReadOnlyList<string> reset) = raw.Normalize();
        return (settings, reset.Count == 0 ? null : $"Some settings were out of range and were reset: {string.Join(", ", reset)}.");
    }

    /// <summary>Null on success, otherwise a message. Called when settings change, never in the input path.</summary>
    public string? Save(PracticeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var config = new ConfigFile();
        config.SetValue("practice", "default_mode", (int)settings.DefaultMode);
        config.SetValue("practice", "target_radius", settings.TargetRadius);
        config.SetValue("practice", "lifetime_ticks", settings.LifetimeTicks);
        config.SetValue("practice", "save_replays", settings.SaveReplays);
        config.SetValue("display", "fullscreen", settings.Fullscreen);
        config.SetValue("audio", "master_volume_percent", settings.MasterVolumePercent);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        Error error = config.Save(_path);
        return error == Error.Ok ? null : $"Settings were not saved ({error}).";
    }

    private void Preserve()
    {
        try
        {
            File.Copy(_path, $"{_path}.corrupt-{DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture)}", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Could not keep a copy of the unreadable settings file: {ex.Message}");
        }
    }
}
