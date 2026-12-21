using System;
using System.Net.WebSockets;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked;
using PrecisionArena.Simulation;

namespace PrecisionArena.Server;

internal sealed partial class PlayerConnection
{
    private static readonly TimeSpan CloseWindow = TimeSpan.FromSeconds(2);

    // Guarded by _gate. A pending save owns this connection's reservation even after its transports close.
    private PendingSave? _pending;
    private ServerErrorMessage? _closeError;
    private uint? _lastChannelResult;

    private sealed record PendingSave(long Id, RoundEndedEvent Ended, MessagePath Path, Task<SaveOutcome> Write)
    {
        public bool Completed => Ended.Result.Terminal == RoundState.Completed;
    }

    private sealed record CloseDelivery(WebSocketCloseStatus Status, ServerErrorMessage? Error, BoundChannel? Channel);

    private async Task SettleAsync(long id, Task<SaveOutcome> write)
    {
        // Even an immediate refusal must leave the submitting call before applying the outcome.
        SaveOutcome outcome = await write.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        lock (_gate)
        {
            if (_pending is not { } pending || pending.Id != id || !ReferenceEquals(pending.Write, write))
            {
                return;
            }

            _pending = null;
            if (_state != ConnectionState.Closed && pending.Path == PathInUse && outcome.Receipt is { } receipt)
            {
                _lastChannelResult = PostLocked(RoundMessages.Settled(id, pending.Ended, receipt));
                CloseIfOverflowedLocked();
                // The drain may have begun before its callback acquired this connection's lock.
                if (_state == ConnectionState.Ready && _lastChannelResult is { } result && (_draining || _registry.IsDraining))
                {
                    // During graceful shutdown WSS must not overtake a channel result. TickReadyLocked
                    // closes on acknowledgement or expiry, and only that close releases the place.
                    _resultSequence = result;
                    _resultDeadlineUs = ServerClock.NowUs + ResultGraceUs;
                    return;
                }
            }

            ReleaseRoundPlaceLocked();
            if (_state == ConnectionState.Closing)
            {
                if (outcome.ErrorCode is not null)
                {
                    FinishCloseLocked(pending.Completed ? outcome.ErrorCode : null);
                }
                else
                {
                    TryFinishCloseLocked(ServerClock.NowUs);
                }
            }
            else if (_state == ConnectionState.Ready)
            {
                if (outcome.ErrorCode is { } failure)
                {
                    FailLocked(failure, SaveErrorDetail(failure));
                }
                else if (_draining)
                {
                    FailStoppingLocked();
                }
            }
        }
    }

    /// <summary>Revoke play immediately. Only the first close can choose the reason and start a delivery window.</summary>
    private void BeginCloseLocked(string? errorCode, string detail, WebSocketCloseStatus status)
    {
        if (_state == ConnectionState.Closed)
        {
            return;
        }

        if (_state == ConnectionState.Closing)
        {
            if (errorCode is null)
            {
                // The socket was lost during the wait.
                FinishCloseLocked();
            }

            return;
        }

        if (_state == ConnectionState.Ready)
        {
            _registry.SignOut(_steamId!.Value, this);
        }

        _state = ConnectionState.Closing;
        _leaderboard.Discard();
        _channelTokens?.Revoke(this);
        _closeStatus = status;
        _closeReason = errorCode is null ? $"connection lost: {detail}" : $"{errorCode}: {detail}";
        if (errorCode is not null)
        {
            string message = detail.Length > PayloadLimits.MaxMessageLength ? detail[..PayloadLimits.MaxMessageLength] : detail;
            _closeError = new ServerErrorMessage { Code = errorCode, Message = message };
        }

        AbortRoundLocked(CloseReason(errorCode));
        if (errorCode is null || _aborted.IsCancellationRequested || _outbox.Overflowed
            || (_switched && _channel is not { Overflowed: false }))
        {
            FinishCloseLocked();
            return;
        }

        TryFinishCloseLocked(ServerClock.NowUs);
        if (_state == ConnectionState.Closing)
        {
            _ = LimitDeliveryAsync();
        }
    }

    /// <summary>
    /// A result queued behind a full datagram can only travel once earlier messages are acknowledged.
    /// Keep ticking the channel until a send includes it. The ordinary drain has its own acknowledgement grace.
    /// </summary>
    private void TryFinishCloseLocked(long nowUs)
    {
        uint? carried = _channel?.TryFlush(nowUs);
        if (_pending is not null)
        {
            return;
        }

        if (_lastChannelResult is { } result && carried <= result
            && (_resultSequence is null || nowUs < _resultDeadlineUs))
        {
            return;
        }

        FinishCloseLocked();
    }

    private async Task LimitDeliveryAsync()
    {
        try
        {
            // One deadline covers both the save and sending the result. SettleAsync still observes a late write.
            await _closing.Task.WaitAsync(CloseWindow);
        }
        catch (TimeoutException)
        {
            lock (_gate)
            {
                if (_state == ConnectionState.Closing)
                {
                    FinishCloseLocked(_pending is { Completed: true } ? RankedErrorCodes.SaveUnconfirmed : null);
                }
            }
        }
    }

    private static string SaveErrorDetail(string code) => code == RankedErrorCodes.SaveFailed
        ? "the round could not be saved"
        : "the round save could not be confirmed";

    private void FinishCloseLocked(string? saveError = null)
    {
        _state = ConnectionState.Closed;
        if (_resultSequence is not null)
        {
            ReleaseRoundPlaceLocked();
        }

        if (saveError is not null)
        {
            _closeError = new ServerErrorMessage { Code = saveError, Message = SaveErrorDetail(saveError) };
        }

        _closing.TrySetResult(new CloseDelivery(_closeStatus, _closeError, _channel));
        _channel = null;
    }

    /// <summary>Completes once the channel has been torn down outside the lock and the final WSS frame posted.</summary>
    private async Task<WebSocketCloseStatus> FinishDeliveryAsync()
    {
        CloseDelivery delivery = await _closing.Task;
        delivery.Channel?.Session.Close(ConnectionClosedReason);

        if (delivery.Error is { } error)
        {
            _outbox.TryPost(RankedCodec.Encode(error));
        }

        _outbox.Complete();
        return delivery.Status;
    }
}
