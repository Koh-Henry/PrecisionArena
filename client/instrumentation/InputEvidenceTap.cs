using System;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>
/// Diagnostics at the samples level only. The practice pointer shows it every input event from <c>_Input</c>, after the
/// pointer has applied motion: it records mouse motion, press and release while the round runs, at the drawn cursor's
/// position, and counts shoot presses for the input consistency check. Never marks events handled, never allocates,
/// never does I/O.
/// </summary>
public sealed class InputEvidenceTap
{
    private readonly RoundDiagnostics _diagnostics;
    private readonly Func<SessionSnapshot?> _presented;

    public InputEvidenceTap(RoundDiagnostics diagnostics, Func<SessionSnapshot?> presented)
    {
        _diagnostics = diagnostics;
        _presented = presented;
    }

    /// <param name="nowUs">The session clock, read before anything touched the event.</param>
    /// <param name="position">The drawn cursor in arena logical units.</param>
    public void Observe(InputEvent @event, long nowUs, Vector2 position)
    {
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

        _diagnostics.Sink.Record(new InputSample(kind, nowUs, position.X, position.Y));
    }
}
