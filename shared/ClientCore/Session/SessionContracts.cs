using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>Nonblocking session boundary. Commands only change state; every event is raised from inside <see cref="Pump"/> or <see cref="Stop"/>.</summary>
public interface ISessionClient : IDisposable
{
    event Action<SessionSnapshot>? StateChanged;

    event Action<ShotOutcomeDto>? ShotResolved;

    event Action<SessionResultDto>? Completed;

    event Action<SessionError>? Failed;

    void Start(SessionStartRequest request);

    void SubmitShot(ShotRequest request);

    void Stop(StopReason reason);

    void Pump();
}

/// <summary>Monotonic microsecond clock. Never decreases.</summary>
public interface ISessionClock
{
    long NowMicroseconds { get; }
}

/// <summary>Source of round IDs and practice seeds.</summary>
public interface ISessionEntropy
{
    /// <summary>Uniform in [0, 2^63).</summary>
    long NextRoundId();

    ulong NextSeed();
}

public sealed class CryptoSessionEntropy : ISessionEntropy
{
    public long NextRoundId() => (long)(NextUInt64() >> 1);

    public ulong NextSeed() => NextUInt64();

    private static ulong NextUInt64()
    {
        Span<byte> bytes = stackalloc byte[8];
        RandomNumberGenerator.Fill(bytes);
        return BinaryPrimitives.ReadUInt64LittleEndian(bytes);
    }
}

public sealed record SessionLimits(
    long CountdownMicroseconds,
    int MaxCatchUpTicksPerPump,
    long MaxBacklogMicroseconds,
    int ShotQueueCapacity)
{
    public static SessionLimits Default { get; } = new(3_000_000, 32, 250_000, 256);
}

public enum SessionPhase { Idle, Preparing, Countdown, Running, Finalizing, Completed, Aborted }

public enum StopReason { Restart, Menu, FocusLoss, DisplayChange }

/// <summary><see cref="SessionSnapshot.State"/> values.</summary>
public static class SessionStates
{
    public const string Idle = "idle";
    public const string Preparing = "preparing";
    public const string Countdown = "countdown";
    public const string Running = "running";
    public const string Finalizing = "finalizing";
    public const string Completed = "completed";
    public const string Aborted = "aborted";
}

/// <summary><see cref="SessionError.Code"/> values.</summary>
public static class SessionErrorCodes
{
    public const string InvalidRequest = "invalidRequest";
    public const string InvalidRules = "invalidRules";
    public const string Busy = "busy";
    public const string DisplayChanged = "displayChanged";
    public const string InternalError = "internalError";
    public const string ConnectionLost = "connectionLost";
    public const string NotSignedIn = "notSignedIn";
    public const string RulesMismatch = "rulesMismatch";
}

/// <summary>Adapter-level <see cref="ShotOutcomeDto.Reason"/> values. Simulation reasons are camelCase <c>RejectReason</c> names.</summary>
public static class ShotReasons
{
    public const string InvalidPayload = "invalidPayload";
    public const string WrongRound = "wrongRound";
    public const string NotRunning = "notRunning";
    public const string QueueOverflow = "queueOverflow";
    public const string BeforeStart = "beforeStart";
    public const string FutureTimestamp = "futureTimestamp";
    public const string RoundNotActive = "roundNotActive";
    public const string NoTarget = "noTarget";
}
