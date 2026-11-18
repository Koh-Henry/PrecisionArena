using System;
using Godot;

namespace PrecisionArena.Client;

/// <summary>Short feedback tones generated as 16-bit PCM in code, so the project ships no binary audio assets.</summary>
public partial class FeedbackAudio : Node
{
    private const int MixRate = 44_100;
    private readonly AudioStreamPlayer[] _players = new AudioStreamPlayer[4];
    private AudioStreamWav _hit = null!;
    private AudioStreamWav _miss = null!;
    private AudioStreamWav _tick = null!;
    private AudioStreamWav _go = null!;
    private int _next;

    public override void _Ready()
    {
        for (int i = 0; i < _players.Length; i++)
        {
            _players[i] = new AudioStreamPlayer();
            AddChild(_players[i]);
        }

        _hit = Tone(880, 0.06);
        _miss = Tone(220, 0.08);
        _tick = Tone(440, 0.08);
        _go = Tone(660, 0.15);
    }

    public void Hit() => Play(_hit);

    public void Miss() => Play(_miss);

    public void Tick() => Play(_tick);

    public void Go() => Play(_go);

    private static AudioStreamWav Tone(double hz, double seconds)
    {
        int samples = (int)(MixRate * seconds);
        var data = new byte[samples * 2];
        for (int i = 0; i < samples; i++)
        {
            double envelope = 1.0 - ((double)i / samples);
            var value = (short)(Math.Sin(2 * Math.PI * hz * i / MixRate) * envelope * 0.4 * short.MaxValue);
            data[2 * i] = (byte)(value & 0xFF);
            data[(2 * i) + 1] = (byte)((value >> 8) & 0xFF);
        }

        return new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = MixRate, Stereo = false, Data = data };
    }

    private void Play(AudioStream stream)
    {
        AudioStreamPlayer player = _players[_next];
        _next = (_next + 1) % _players.Length;
        player.Stream = stream;
        player.Play();
    }
}
