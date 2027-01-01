using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.ClientCore;
using PrecisionArena.ClientCore.Channel;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked;

namespace PrecisionArena.RankedBot;

/// <param name="AcquisitionMinMs">Shortest time from a target first showing to the bot's shot.</param>
/// <param name="AcquisitionMaxMs">Longest time from a target first showing to the bot's shot.</param>
/// <param name="FrameHz">How often the bot's thread pumps the session.</param>
/// <param name="Seed">Seed of the acquisition-time draws.</param>
/// <param name="UseChannel">Whether the bot offers the round channel; otherwise it plays over WSS alone.</param>
public sealed record BotOptions(int AcquisitionMinMs = 250, int AcquisitionMaxMs = 600, int FrameHz = 240, int Seed = 1, bool UseChannel = true);

/// <summary>What one bot round looked like from the game's side. <see cref="Rejections"/> counts rejected decisions by reason.</summary>
public sealed record BotRoundReport(
    SessionResultDto Result,
    int ShotsFired,
    int ShotsHit,
    IReadOnlyDictionary<string, int> Rejections,
    RankedDisplayStats Display,
    TimeSpan WallTime,
    string Transport);

/// <summary>
/// Plays one ranked round through the real game-side client on a dedicated frame thread, clicking each target's centre
/// after a random acquisition time. It asserts nothing: it reports what it saw, and throws when the round fails.
/// </summary>
public sealed class RankedBot(RankedServerEndpoint endpoint, ISteamIdentity identity, BotOptions options)
{
    public Task<BotRoundReport> PlayRoundAsync(CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<BotRoundReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => Run(completion, cancellationToken)) { IsBackground = true, Name = $"ranked-bot-{identity.SteamId}" };
        thread.Start();
        return completion.Task;
    }

    private void Run(TaskCompletionSource<BotRoundReport> completion, CancellationToken cancellationToken)
    {
        try
        {
            completion.SetResult(Play(cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            completion.SetCanceled(cancellationToken);
        }
        catch (Exception ex)
        {
            completion.SetException(ex);
        }
    }

    private BotRoundReport Play(CancellationToken cancellationToken)
    {
        var wall = Stopwatch.StartNew();
        var clock = new StopwatchClock();
        IRankedTransport transport = options.UseChannel ? new ChannelRankedTransport(clock) : new WebSocketRankedTransport(clock);
        using var connection = new RankedConnection(transport);
        connection.SignInAsync(endpoint, identity, "ranked-bot", "none", cancellationToken).GetAwaiter().GetResult();
        using var session = new RankedSessionClient(connection, clock);

        var random = new Random(options.Seed);
        var rejections = new Dictionary<string, int>();
        var factory = new ShotRequestFactory();
        SessionSnapshot? snapshot = null;
        SessionResultDto? result = null;
        SessionError? failure = null;
        int shotsFired = 0;
        int shotsHit = 0;
        int shownId = -1;
        long shownAtUs = 0;
        long acquisitionUs = 0;
        int shotId = -1;

        // Starts a showing: the acquisition time is drawn afresh and measured from now.
        void ShowAgain()
        {
            shownAtUs = clock.NowMicroseconds;
            acquisitionUs = random.Next(options.AcquisitionMinMs, options.AcquisitionMaxMs + 1) * 1000L;
        }

        session.StateChanged += s =>
        {
            snapshot = s;
            if (factory.RoundId != s.RoundId)
            {
                factory.Reset(s.RoundId);
            }

            if (s.Targets.Count > 0 && s.Targets[0].Id != shownId)
            {
                shownId = s.Targets[0].Id;
                ShowAgain();
            }
        };
        session.ShotResolved += o =>
        {
            if (o.Status == RankedShotStatuses.Hit)
            {
                shotsHit++;
                return;
            }

            if (o.Status == RankedShotStatuses.Rejected)
            {
                string reason = o.Reason ?? "unknown";
                rejections[reason] = rejections.GetValueOrDefault(reason) + 1;
            }

            // A miss or rejection leaves the same target shown, and a player would shoot at it again: one shot per showing.
            if (shotId == shownId)
            {
                shotId = -1;
                ShowAgain();
            }
        };
        session.Completed += r => result = r;
        session.Failed += e => failure ??= e;

        // A round message sent over WSS before the offer is handled makes the transport decline the channel, so the bot waits.
        if (transport is ChannelRankedTransport channel)
        {
            WaitForChannel(channel, clock, cancellationToken);
        }

        string transportName = transport is ChannelRankedTransport { ChannelState: ChannelState.Bound } ? RankedTransports.Channel : RankedTransports.Wss;

        session.Start(new SessionStartRequest
        {
            SchemaVersion = ProtocolVersion.Current,
            RulesetId = RulesetCatalog.ChaosClickV1Id,
            InputCategory = "bot",
            CustomRules = null,
        });

        long frameUs = 1_000_000L / options.FrameHz;
        long nextFrameUs = clock.NowMicroseconds;
        while (result is null && failure is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            session.Pump();

            if (snapshot is { Targets.Count: > 0 } s && s.Targets[0].Id != shotId && clock.NowMicroseconds - shownAtUs >= acquisitionUs)
            {
                VisibleTargetDto target = s.Targets[0];
                shotId = target.Id;
                shotsFired++;
                session.SubmitShot(factory.Next(clock.NowMicroseconds, target.Cx, target.Cy, s.SnapshotId));
            }

            nextFrameUs = Math.Max(nextFrameUs + frameUs, clock.NowMicroseconds);
            for (long wait = nextFrameUs - clock.NowMicroseconds; wait > 0; wait = nextFrameUs - clock.NowMicroseconds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Thread.Sleep(wait >= 1000 ? 1 : 0);
            }
        }

        if (failure is { } error)
        {
            throw new RankedRoundFailedException(error.Code, error.Message);
        }

        wall.Stop();
        return new BotRoundReport(result!, shotsFired, shotsHit, rejections, session.Stats, wall.Elapsed, transportName);
    }

    private static void WaitForChannel(ChannelRankedTransport channel, StopwatchClock clock, CancellationToken cancellationToken)
    {
        long deadlineUs = clock.NowMicroseconds + ((ChannelLimits.GiveUpMs + 1000) * 1000L);
        while (channel.ChannelState is ChannelState.None or ChannelState.Attempting && clock.NowMicroseconds < deadlineUs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Thread.Sleep(5);
        }
    }
}
