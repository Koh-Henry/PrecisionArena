using System.Linq;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Long-lived services owned by <see cref="Main"/>. Screens get sessions from here and never see the concrete session type.</summary>
public sealed class AppServices
{
    private readonly ISessionEntropy _entropy;

    public AppServices(ISessionClock clock, ISessionEntropy entropy)
    {
        Clock = clock;
        _entropy = entropy;
    }

    public ISessionClock Clock { get; }

    /// <summary>The last round that reached Running and ended, for diagnostics and the smoke harness.</summary>
    public CompletedRound? LastRound { get; private set; }

    public int RoundsEnded { get; private set; }

    /// <summary>Creates a session and subscribes first, so round bookkeeping runs before any screen handler.</summary>
    public ISessionClient CreateSession()
    {
        var session = new LocalPracticeSession(Clock, _entropy);
        session.Completed += _ => OnRoundEnded(session);
        return session;
    }

    private void OnRoundEnded(LocalPracticeSession session)
    {
        if (session.LastRound is not { } round)
        {
            return;
        }

        RoundsEnded++;
        LastRound = round;
        if (!round.SelfCheck.Passed)
        {
            GD.PushError($"Replay self-check failed for round {round.Result.RoundId}: {string.Join("; ", round.SelfCheck.Mismatches.Take(5))}");
        }
    }
}
