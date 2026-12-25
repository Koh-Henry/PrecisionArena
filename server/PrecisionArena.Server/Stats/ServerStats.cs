using System;
using System.Collections.Generic;
using System.Threading;

namespace PrecisionArena.Server;

/// <summary>
/// The counts behind the stats log. Called from many threads, some under a connection's lock, so every call is a short
/// lock around plain fields and calls nothing outside this class.
/// </summary>
public sealed class ServerStats
{
    /// <summary>
    /// The most round-trip samples kept per interval; the rest are dropped. A full server (64 connections) pings
    /// 4 times a second, so one connection gives 240 samples a minute and 64 give 15,360.
    /// </summary>
    public const int MaxRttSamples = 16_000;

    private readonly Lock _gate = new();

    // Guarded by _gate.
    private int _connectionsRefused;
    private int _signInFailures;
    private int _roundsStarted;
    private int _roundsCompleted;
    private int _roundsAborted;
    private int _saveFailures;
    private int _lateRejections;
    private List<long> _rttUs = [];

    /// <summary>A connection was turned away over a cap, or while the server stops.</summary>
    public void ConnectionRefused()
    {
        lock (_gate)
        {
            _connectionsRefused++;
        }
    }

    /// <summary>A verification did not accept: rejected, timed out, failed, or withdrawn by Steam meanwhile.</summary>
    public void SignInFailed()
    {
        lock (_gate)
        {
            _signInFailures++;
        }
    }

    public void RoundStarted()
    {
        lock (_gate)
        {
            _roundsStarted++;
        }
    }

    /// <summary>Once per started round: <paramref name="completed"/> when it ran to its end, otherwise it was aborted.</summary>
    public void RoundEnded(bool completed)
    {
        lock (_gate)
        {
            if (completed)
            {
                _roundsCompleted++;
            }
            else
            {
                _roundsAborted++;
            }
        }
    }

    /// <summary>Once for each failed or unconfirmed save, including a refused submission.</summary>
    public void SaveFailed()
    {
        lock (_gate)
        {
            _saveFailures++;
        }
    }

    /// <summary>A shot decided Rejected with reason <c>late</c>.</summary>
    public void LateRejection()
    {
        lock (_gate)
        {
            _lateRejections++;
        }
    }

    /// <summary>A round-trip time in microseconds; dropped past <see cref="MaxRttSamples"/> in one interval.</summary>
    public void Rtt(long rttUs)
    {
        lock (_gate)
        {
            if (_rttUs.Count < MaxRttSamples)
            {
                _rttUs.Add(rttUs);
            }
        }
    }

    /// <summary>The counts since the last snapshot, then resets them.</summary>
    public ServerStatsSnapshot TakeSnapshot(int connections)
    {
        List<long> samples;
        int refused, failures, started, completed, aborted, saveFailures, late;
        lock (_gate)
        {
            (refused, failures, started, completed, aborted, saveFailures, late) =
                (_connectionsRefused, _signInFailures, _roundsStarted, _roundsCompleted, _roundsAborted, _saveFailures, _lateRejections);
            (_connectionsRefused, _signInFailures, _roundsStarted, _roundsCompleted, _roundsAborted, _saveFailures, _lateRejections) =
                (0, 0, 0, 0, 0, 0, 0);
            samples = _rttUs;
            _rttUs = [];
        }

        // Sorted outside the lock: the swap above is all that had to be atomic.
        samples.Sort();
        return new ServerStatsSnapshot(
            connections, refused, failures, started, completed, aborted, saveFailures, late, Percentile(samples, 50), Percentile(samples, 95));
    }

    /// <summary>Nearest rank, in milliseconds; null with no samples.</summary>
    private static double? Percentile(List<long> sortedUs, int percent)
    {
        if (sortedUs.Count == 0)
        {
            return null;
        }

        int rank = (int)Math.Ceiling(percent / 100.0 * sortedUs.Count);
        return sortedUs[Math.Clamp(rank, 1, sortedUs.Count) - 1] / 1000.0;
    }
}

/// <summary>One interval's counts; the percentiles are nearest-rank, and null with no samples.</summary>
public sealed record ServerStatsSnapshot(
    int Connections,
    int ConnectionsRefused,
    int SignInFailures,
    int RoundsStarted,
    int RoundsCompleted,
    int RoundsAborted,
    int SaveFailures,
    int LateRejections,
    double? RttP50Ms,
    double? RttP95Ms);
