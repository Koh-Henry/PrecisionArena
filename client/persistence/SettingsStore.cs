using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Godot ConfigFile at &lt;data&gt;/settings.cfg, validated by <see cref="PracticeSettings.Normalize"/>. An unreadable original must be preserved before writing defaults.</summary>
public sealed class SettingsStore
{
    public const string FileName = "settings.cfg";
    private const string SavingDisabled = "Settings will not be saved. Restart the game when the original file is accessible.";
    private static readonly SettingKey DefaultMode = new("practice", "default_mode");
    private static readonly SettingKey TargetRadius = new("practice", "target_radius");
    private static readonly SettingKey LifetimeTicks = new("practice", "lifetime_ticks");
    private static readonly SettingKey SaveReplays = new("practice", "save_replays");
    private static readonly SettingKey Fullscreen = new("display", "fullscreen");
    private static readonly SettingKey MasterVolumePercent = new("audio", "master_volume_percent");
    private static readonly SettingKey SensitivityHundredths = new("mouse", "sensitivity_hundredths");
    private static readonly SettingKey CursorLook = new("cursor", "style");
    private static readonly SettingKey CursorSize = new("cursor", "size");
    private static readonly SettingKey CursorTrail = new("cursor", "trail");

    private readonly string _path;
    private bool _savingDisabled;

    public SettingsStore(string dataDirectory) => _path = Path.Combine(dataDirectory, FileName);

    public (PracticeSettings Settings, string? Message) Load()
    {
        // File.Exists also returns false on access errors. Only a genuinely missing file is a fresh start.
        try
        {
            _ = File.GetAttributes(_path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return (PracticeSettings.Defaults, _savingDisabled ? SavingDisabled : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _savingDisabled = true;
            return (PracticeSettings.Defaults, $"Could not access settings. Using defaults. {SavingDisabled}");
        }

        using var config = new ConfigFile();
        Error error = config.Load(_path);
        if (error != Error.Ok)
        {
            // Rewrite defaults only once the original is safely copied aside, so the copy isn't repeated on every launch.
            _savingDisabled = !CorruptCopies.TryPreserve(new PhysicalFileStore(), _path, DateTimeOffset.UtcNow);
            if (_savingDisabled)
            {
                return (PracticeSettings.Defaults, $"Could not read ({error}) or back up settings. Using defaults. {SavingDisabled}");
            }

            string? saveError = Save(PracticeSettings.Defaults);
            return (PracticeSettings.Defaults, $"Settings could not be read ({error}). A copy was kept and defaults are used.{(saveError is null ? string.Empty : " " + saveError)}");
        }

        _savingDisabled = false;
        PracticeSettings defaults = PracticeSettings.Defaults;
        var raw = new PracticeSettings(
            (PracticeMode)DefaultMode.Read(config, (int)defaults.DefaultMode).AsInt32(),
            TargetRadius.Read(config, defaults.TargetRadius).AsInt32(),
            LifetimeTicks.Read(config, defaults.LifetimeTicks).AsInt32(),
            Fullscreen.Read(config, defaults.Fullscreen).AsBool(),
            MasterVolumePercent.Read(config, defaults.MasterVolumePercent).AsInt32(),
            SaveReplays.Read(config, defaults.SaveReplays).AsBool(),
            SensitivityHundredths.Read(config, defaults.SensitivityHundredths).AsInt32(),
            CursorLook.Read(config, defaults.CursorLook).AsString(),
            CursorSize.Read(config, defaults.CursorSize).AsInt32(),
            CursorTrail.Read(config, defaults.CursorTrail).AsBool());
        (PracticeSettings settings, IReadOnlyList<string> reset) = raw.Normalize(CursorLooks.Ids);
        return (settings, reset.Count == 0 ? null : $"Some settings were out of range and were reset: {string.Join(", ", reset)}.");
    }

    /// <summary>Saves synchronously on recovery, leaving settings or toggling fullscreen between rounds. Returns an error message on failure.</summary>
    public string? Save(PracticeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (_savingDisabled)
        {
            return SavingDisabled;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "Settings were not saved. Could not create the settings directory.";
        }

        using var config = new ConfigFile();
        DefaultMode.Write(config, (int)settings.DefaultMode);
        TargetRadius.Write(config, settings.TargetRadius);
        LifetimeTicks.Write(config, settings.LifetimeTicks);
        SaveReplays.Write(config, settings.SaveReplays);
        Fullscreen.Write(config, settings.Fullscreen);
        MasterVolumePercent.Write(config, settings.MasterVolumePercent);
        SensitivityHundredths.Write(config, settings.SensitivityHundredths);
        CursorLook.Write(config, settings.CursorLook);
        CursorSize.Write(config, settings.CursorSize);
        CursorTrail.Write(config, settings.CursorTrail);
        Error error = config.Save(_path);
        return error == Error.Ok ? null : $"Settings were not saved ({error}).";
    }

    private readonly record struct SettingKey(string Section, string Name)
    {
        public Variant Read(ConfigFile config, Variant fallback) => config.GetValue(Section, Name, fallback);

        public void Write(ConfigFile config, Variant value) => config.SetValue(Section, Name, value);
    }
}
