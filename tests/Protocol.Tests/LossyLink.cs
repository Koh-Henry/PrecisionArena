using System;
using System.Collections.Generic;
using System.Linq;

namespace PrecisionArena.Protocol.Tests;

/// <summary>Two delivery ends joined by a virtual clock stepped 1 ms at a time, a one-way delay and per-direction loss.</summary>
internal sealed class LossyLink
{
    private readonly long _delayUs;
    private readonly Func<int, bool> _dropAToB;
    private readonly Func<int, bool> _dropBToA;
    private readonly List<(long At, bool ToB, byte[] Datagram)> _inFlight = [];
    private int _sentAToB;
    private int _sentBToA;

    public LossyLink(long delayUs, Func<int, bool>? dropAToB = null, Func<int, bool>? dropBToA = null)
    {
        _delayUs = delayUs;
        _dropAToB = dropAToB ?? (_ => false);
        _dropBToA = dropBToA ?? (_ => false);
    }

    public ChannelDelivery A { get; } = new();
    public ChannelDelivery B { get; } = new();
    public long NowUs { get; private set; }
    public List<ChannelDelivered> DeliveredToA { get; } = [];
    public List<ChannelDelivered> DeliveredToB { get; } = [];

    public List<long> SentAToBAt { get; } = [];
    public List<long> SentBToAAt { get; } = [];

    public void Run(long untilUs, Action<long>? onStep = null)
    {
        for (; NowUs <= untilUs; NowUs += 1000)
        {
            foreach (var due in _inFlight.Where(f => f.At <= NowUs).ToList())
            {
                _inFlight.Remove(due);
                var receiver = due.ToB ? B : A;
                var receipt = receiver.Receive(due.Datagram, NowUs);
                if (!receipt.Ok)
                    throw new InvalidOperationException(receipt.Error);
                (due.ToB ? DeliveredToB : DeliveredToA).AddRange(receipt.Delivered);
            }
            onStep?.Invoke(NowUs);
            if (A.Poll(NowUs) is { } fromA && Record(SentAToBAt) && !_dropAToB(_sentAToB++))
                _inFlight.Add((NowUs + _delayUs, true, fromA));
            if (B.Poll(NowUs) is { } fromB && Record(SentBToAAt) && !_dropBToA(_sentBToA++))
                _inFlight.Add((NowUs + _delayUs, false, fromB));
        }
    }

    private bool Record(List<long> log)
    {
        log.Add(NowUs);
        return true;
    }
}
