using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using PrecisionArena.ClientCore;
using PrecisionArena.RankedBot;
using PrecisionArena.ClientCore.Channel;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.Server;

namespace PrecisionArena.Ranked.NetworkGate;

/// <summary>
/// Measures DTLS handshakes against an in-process <see cref="ChannelListener"/>: no bots and no rounds, just links that
/// connect and close. The shell script shapes the loopback interface first.
/// </summary>
public static class HandshakeRun
{
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(6);

    public static async Task<HandshakeReport> RunAsync(string profile, int attempts, int parallel)
    {
        using X509Certificate2 certificate = TestCertificates.CreateServer();
        string pin = CertificatePin.Compute(certificate);

        // A disposed link aborts without a close_notify, so its server session lingers until the listener drops it. Every
        // link comes from loopback, so the session limits are raised to the run's size: only handshakes are measured here.
        // The same goes for the unverified-datagram limit: each handshake sends a couple (a hello, then one with the cookie)
        // and more when a flight is lost, so a run's worth from one address would otherwise trip the default of 10 a second.
        using var listener = new ChannelListener(
            new ChannelListenerOptions(IPAddress.Loopback, 0, MaxSessions: attempts, MaxSessionsPerAddress: attempts, MaxUnverifiedPerAddressPerSecond: attempts * 10),
            ChannelCredentials.FromCertificate(certificate),
            new IdleSink(),
            NullLogger.Instance);
        listener.Start();
        int port = listener.Port;

        var clock = new StopwatchClock();
        using var limiter = new SemaphoreSlim(parallel);
        Task<(int? DurationMs, string? Failure)>[] tasks = Enumerable.Range(0, attempts).Select(async i =>
        {
            await limiter.WaitAsync();
            try
            {
                using var timeout = new CancellationTokenSource(AttemptTimeout);
                long started = Stopwatch.GetTimestamp();
                using ChannelLink link = await ChannelLink.ConnectAsync("127.0.0.1", port, pin, clock, timeout.Token);
                return ((int?)(int)Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds), (string?)null);
            }
            catch (Exception ex)
            {
                string reason = ex is OperationCanceledException ? $"timed out after {AttemptTimeout.TotalSeconds:F0}s" : ex.Message;
                return ((int?)null, $"handshake {i}: {reason}");
            }
            finally
            {
                limiter.Release();
            }
        }).ToArray();

        var results = await Task.WhenAll(tasks);
        return GateScoring.ScoreHandshakes(
            profile,
            results.Select(r => r.DurationMs).ToArray(),
            results.Where(r => r.Failure is not null).Select(r => r.Failure!).ToArray());
    }

    private sealed class IdleSink : IChannelSessionSink
    {
        public void OnEstablished(ChannelSession session)
        {
        }

        public void OnDatagram(ChannelSession session, byte[] datagram, long arrivalUs)
        {
        }

        public void OnClosed(ChannelSession session, string reason)
        {
        }
    }
}
