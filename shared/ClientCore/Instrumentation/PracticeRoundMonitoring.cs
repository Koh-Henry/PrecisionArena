using System;

namespace PrecisionArena.ClientCore;

/// <summary>
/// Starts protection and optional diagnostics once for each round that reaches Running.
/// The service ends protection and saves the report in its deferred completion callback.
/// </summary>
public static class PracticeRoundMonitoring
{
    public static void Attach(LocalPracticeSession session, Action<long> beginProtection, RoundDiagnostics? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(beginProtection);

        long started = LocalPracticeSession.NoRound;
        session.StateChanged += snapshot =>
        {
            // A late first pump can publish only the terminal snapshot. LastRound distinguishes
            // that case from cancelling a countdown, which also publishes "aborted".
            if (snapshot.State != SessionStates.Running && session.LastRound?.Result.RoundId != snapshot.RoundId)
            {
                return;
            }

            if (snapshot.RoundId != started)
            {
                started = snapshot.RoundId;
                beginProtection(started);
                diagnostics?.Begin(started);
            }

            diagnostics?.OnSnapshot(snapshot);
        };
    }
}
