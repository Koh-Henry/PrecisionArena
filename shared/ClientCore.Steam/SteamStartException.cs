using System;

namespace PrecisionArena.ClientCore.Steam;

public enum SteamStartFailure { SteamNotRunning, NativeLibraryMissing, VersionMismatch, Other }

/// <summary>Steam could not start. <see cref="Exception.Message"/> is player-facing copy.</summary>
public sealed class SteamStartException(SteamStartFailure failure, string message) : Exception(message)
{
    public SteamStartFailure Failure { get; } = failure;
}
