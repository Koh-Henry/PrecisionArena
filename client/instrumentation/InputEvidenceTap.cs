using System;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>
/// Diagnostics at the samples level only. Sees every mouse event in <c>_Input</c>, before GUI and <c>_UnhandledInput</c>:
/// reads the clock first, records motion, press and release while the round runs, and counts shoot presses for the
/// input consistency check. Never marks events handled, never allocates, never does I/O.
/// </summary>
public partial class InputEvidenceTap : Node
{
    private RoundDiagnostics _diagnostics = null!;
    private ISessionClock _clock = null!;
    private ArenaView _arena = null!;
    private Func<SessionSnapshot?> _presented = null!;

    public void Init(RoundDiagnostics diagnostics, ISessionClock clock, ArenaView arena, Func<SessionSnapshot?> presented)
    {
        _diagnostics = diagnostics;
        _clock = clock;
        _arena = arena;
        _presented = presented;
    }

    public override void _Input(InputEvent @event)
    {
        long now = _clock.NowMicroseconds;
        if (@event is not InputEventMouse mouse || !_diagnostics.Capturing || _presented() is not { State: SessionStates.Running })
        {
            return;
        }

        InputSampleKind kind;
        if (mouse is InputEventMouseMotion)
        {
            kind = InputSampleKind.Motion;
        }
        else if (mouse is InputEventMouseButton { ButtonIndex: MouseButton.Left } button)
        {
            kind = button.Pressed ? InputSampleKind.Press : InputSampleKind.Release;
            if (button.Pressed && button.IsActionPressed(InputActions.Shoot, false, true))
            {
                _diagnostics.OnTapPress();
            }
        }
        else
        {
            return;
        }

        // The same transform MakeInputLocal applies, without allocating an event copy.
        Vector2 local = _arena.GetGlobalTransformWithCanvas().AffineInverse() * mouse.Position;
        _diagnostics.Sink.Record(new InputSample(kind, now, local.X, local.Y));
    }
}
