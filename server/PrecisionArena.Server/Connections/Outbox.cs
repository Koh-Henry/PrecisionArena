using System.Threading.Channels;

namespace PrecisionArena.Server;

/// <summary>
/// A connection's bounded queue of encoded frames. Posting never blocks, so it is safe under the connection's
/// lock; a client that stops reading fills the outbox and is disconnected instead of stalling anyone else.
/// </summary>
public sealed class Outbox
{
    private readonly Channel<byte[]> _channel;
    private volatile bool _overflowed;
    private volatile bool _completed;

    public Outbox(int capacity)
    {
        _channel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
        });
    }

    /// <summary>
    /// False once the outbox is full (setting <see cref="Overflowed"/>), has overflowed, or is completed. After an
    /// overflow nothing more is written, even if the reader frees room, so the frames that follow a gap never go out.
    /// </summary>
    public bool TryPost(byte[] frame)
    {
        if (_overflowed)
        {
            return false;
        }

        if (_channel.Writer.TryWrite(frame))
        {
            return true;
        }

        if (!_completed)
        {
            _overflowed = true;
        }

        return false;
    }

    public bool Overflowed => _overflowed;

    public ChannelReader<byte[]> Reader => _channel.Reader;

    /// <summary>No more frames; the reader finishes once it has drained the ones already posted.</summary>
    public void Complete()
    {
        _completed = true;
        _channel.Writer.TryComplete();
    }
}
