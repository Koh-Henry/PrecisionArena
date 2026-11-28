using System;
using System.Collections.Generic;

namespace PrecisionArena.Ranked;

public sealed class RttEstimator
{
    private readonly int _window;
    private readonly List<PingSample> _samples = new();

    public RttEstimator(int window)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(window, 1);
        _window = window;
    }

    public void Add(PingSample sample)
    {
        if (sample.ReceivedUs < sample.SentUs)
        {
            throw new ArgumentException("A ping reply cannot arrive before it was sent.", nameof(sample));
        }

        _samples.Add(sample);
        if (_samples.Count > _window)
        {
            _samples.RemoveAt(0);
        }
    }

    public IReadOnlyList<PingSample> Recent => _samples;

    public long EstimateUs
    {
        get
        {
            long largest = 0;
            foreach (PingSample s in _samples)
            {
                largest = Math.Max(largest, s.RttUs);
            }

            return largest;
        }
    }

    public int EstimateTicks => RttMath.EstimateTicks(_samples, _samples.Count, _window);
}
