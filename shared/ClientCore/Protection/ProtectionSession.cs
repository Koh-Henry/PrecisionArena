using System;

namespace PrecisionArena.ClientCore;

public enum ProtectionState { Unprotected, Initializing, Active, Degraded, Failed }

/// <summary>What the protection component says about itself. It proves nothing and is never shown as a trust claim.</summary>
public sealed record ProtectionStatus(ProtectionState State, string Provider, string? Detail)
{
    public string Claim { get; init; } = State switch
    {
        ProtectionState.Initializing => "checking",
        ProtectionState.Unprotected => "none",
        _ => "check_unavailable",
    };
    public RepairRecommendation? Repair { get; init; }

    /// <summary>The one startup log line, e.g. <c>Protection: unprotected (none)</c>.</summary>
    public string ToLogLine() =>
        $"Protection: {State.ToString().ToLowerInvariant()} ({Provider}){(Detail is null ? string.Empty : ": " + Detail)}";
}

/// <summary>
/// P3/P4 seam. Called once at startup, when a round first runs, and in the deferred end-of-round call;
/// never per frame or from an input callback. Practice never depends on it.
/// </summary>
public interface IProtectionSession : IDisposable
{
    ProtectionStatus Status { get; }

    void Initialize();

    void BeginRound(long roundId);

    void EndRound(long roundId);
}

/// <summary>The only implementation that ships in Phase 1: the truthful "nothing protects this build".</summary>
public sealed class UnprotectedSession : IProtectionSession
{
    public static ProtectionStatus UnprotectedStatus { get; } = new(ProtectionState.Unprotected, "none", null);

    public ProtectionStatus Status => UnprotectedStatus;

    public void Initialize()
    {
    }

    public void BeginRound(long roundId)
    {
    }

    public void EndRound(long roundId)
    {
    }

    public void Dispose()
    {
    }
}

/// <summary>
/// Contains the seam: an exception from any call switches the status to <see cref="ProtectionState.Failed"/>
/// with the exception type, reports one warning, and skips every later call. A missing component is normal in Phase 1.
/// </summary>
public sealed class ProtectionGuard : IDisposable
{
    private readonly IProtectionSession _session;
    private readonly Action<string> _warn;
    private readonly string _provider = "unknown";
    private ProtectionStatus? _failed;
    private bool _warned;

    /// <summary>Only the visible main menu consumes a warning. A round never polls the checker.</summary>
    public string? TakeMenuWarning()
    {
        if (_warned) return null;
        string? warning = Status.Claim switch
        {
            "files_changed" => "Some game files are missing or changed. Extract a fresh copy into an empty folder. You can still practice.",
            "check_unavailable" => "The game couldn't check its files. You can still practice.",
            _ => null,
        };
        _warned = warning is not null;
        return warning;
    }

    public ProtectionGuard(IProtectionSession session, Action<string> warn)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(warn);
        _session = session;
        _warn = warn;
        try
        {
            _provider = session.Status.Provider;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Fail(ex);
        }
    }

    public ProtectionStatus Status
    {
        get
        {
            if (_failed is not null)
            {
                return _failed;
            }

            try
            {
                return _session.Status;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return Fail(ex);
            }
        }
    }

    public void Initialize() => Call(_session.Initialize);

    public void BeginRound(long roundId) => Call(() => _session.BeginRound(roundId));

    public void EndRound(long roundId) => Call(() => _session.EndRound(roundId));

    /// <summary>Always attempted, even after a failure; an exception here is only swallowed.</summary>
    public void Dispose()
    {
        try
        {
            _session.Dispose();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Shutting down: nothing is left to report to.
        }
    }

    private void Call(Action action)
    {
        if (_failed is not null)
        {
            return;
        }

        try
        {
            action();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Fail(ex);
        }
    }

    private ProtectionStatus Fail(Exception ex)
    {
        _failed = new ProtectionStatus(ProtectionState.Failed, _provider, ex.GetType().Name);
        _warn($"Protection failed ({ex.GetType().Name}); practice continues unprotected.");
        return _failed;
    }
}
