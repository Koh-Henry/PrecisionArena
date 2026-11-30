using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using Org.BouncyCastle.Tls;
using PrecisionArena.Protocol;

namespace PrecisionArena.Ranked.TestSupport;

/// <summary>Two connected in-memory datagram transports: what one sends, the other receives. Lossless unless told to drop.</summary>
public sealed class DatagramPipe
{
    /// <param name="dropClientToServer">Takes the index (from 0) of each client datagram; true loses it.</param>
    public static (DatagramTransport Client, DatagramTransport Server) Create(Func<int, bool>? dropClientToServer = null)
    {
        var toServer = new BlockingCollection<byte[]>();
        var toClient = new BlockingCollection<byte[]>();
        return (new End(toClient, toServer, dropClientToServer), new End(toServer, toClient, null));
    }

    private sealed class End : DatagramTransport
    {
        private readonly BlockingCollection<byte[]> _inbox;
        private readonly BlockingCollection<byte[]> _outbox;
        private readonly Func<int, bool>? _drop;
        private int _sent;
        private volatile bool _closed;

        public End(BlockingCollection<byte[]> inbox, BlockingCollection<byte[]> outbox, Func<int, bool>? drop)
        {
            _inbox = inbox;
            _outbox = outbox;
            _drop = drop;
        }

        public int GetReceiveLimit() => ChannelLimits.UdpPayloadLimit;

        public int GetSendLimit() => ChannelLimits.UdpPayloadLimit;

        public int Receive(byte[] buf, int off, int len, int waitMillis)
        {
            if (_closed)
            {
                throw new IOException("The pipe end is closed.");
            }

            // 0 means wait forever, as it does for a BouncyCastle DatagramReceiver.
            var timeout = waitMillis <= 0 ? Timeout.Infinite : waitMillis;
            if (!_inbox.TryTake(out var datagram, timeout))
            {
                return -1;
            }

            var count = Math.Min(len, datagram.Length);
            Buffer.BlockCopy(datagram, 0, buf, off, count);
            return count;
        }

        public int Receive(Span<byte> buffer, int waitMillis)
        {
            var array = new byte[buffer.Length];
            var count = Receive(array, 0, array.Length, waitMillis);
            if (count > 0)
            {
                array.AsSpan(0, count).CopyTo(buffer);
            }

            return count;
        }

        public void Send(byte[] buf, int off, int len)
        {
            if (_closed)
            {
                throw new IOException("The pipe end is closed.");
            }

            if (len > ChannelLimits.UdpPayloadLimit)
            {
                throw new IOException("Datagram larger than the send limit.");
            }

            var index = Interlocked.Increment(ref _sent) - 1;
            if (_drop?.Invoke(index) == true)
            {
                return;
            }

            var copy = new byte[len];
            Buffer.BlockCopy(buf, off, copy, 0, len);
            _outbox.Add(copy);
        }

        public void Send(ReadOnlySpan<byte> buffer) => Send(buffer.ToArray(), 0, buffer.Length);

        public void Close() => _closed = true;
    }
}
