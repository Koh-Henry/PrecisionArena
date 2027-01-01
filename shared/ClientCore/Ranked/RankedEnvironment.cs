using System;

namespace PrecisionArena.ClientCore;

/// <summary>Lazy platform operations. The coordinator calls these in order on a background worker.</summary>
public interface IRankedEnvironment
{
    /// <summary>Return a validated endpoint or throw before Steam starts.</summary>
    RankedConfig ReadConfig();
    IRankedIdentity StartIdentity();
    IRankedTransport CreateTransport(ISessionClock clock);
}

public interface IRankedIdentity : ISteamIdentity, ISteamSocial, IDisposable;

public sealed class SteamSignedOutException()
    : InvalidOperationException("Steam is signed out. Sign in to Steam, then try again.");

/// <summary>Steam startup or callback failure translated by the platform adapter.</summary>
public sealed class RankedEnvironmentException(string code) : Exception(code)
{
    public const string MissingRuntime = "missingRuntime";
    public const string SteamClosed = "steamClosed";
    public const string AuthenticationUnavailable = "authenticationUnavailable";

    public string Code { get; } = code;
}
