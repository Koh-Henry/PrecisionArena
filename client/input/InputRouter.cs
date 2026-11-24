using System;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>Turns left-button presses during Running into shot requests at the drawn cursor. Reads the session clock first; does no I/O.</summary>
public partial class InputRouter : Node
{
    private readonly ShotRequestFactory _factory = new();
    private ISessionClient _session = null!;
    private ISessionClock _clock = null!;
    private ArenaView _arena = null!;
    private PracticePointer _pointer = null!;
    private Func<SessionSnapshot?> _presented = null!;
    private RoundDiagnostics? _diagnostics;

    public int Submitted { get; private set; }

    public int IgnoredOutsideArena { get; private set; }

    public ShotRequest? LastRequest { get; private set; }

    public void Init(ISessionClient session, ISessionClock clock, ArenaView arena, PracticePointer pointer, Func<SessionSnapshot?> presented, RoundDiagnostics? diagnostics = null)
    {
        _session = session;
        _clock = clock;
        _arena = arena;
        _pointer = pointer;
        _presented = presented;
        _diagnostics = diagnostics;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton { Pressed: true } button)
        {
            return;
        }

        long timestamp = _clock.NowMicroseconds;
        if (!button.IsActionPressed(InputActions.Shoot, false, true))
        {
            return;
        }

        SessionSnapshot? presented = _presented();
        if (presented is null || presented.State != SessionStates.Running)
        {
            return;
        }

        GetViewport().SetInputAsHandled();
        if (_factory.RoundId != presented.RoundId)
        {
            _factory.Reset(presented.RoundId);
        }

        if (!ArenaQuantizer.TryQuantize(_pointer.Position.X, _pointer.Position.Y, out int x, out int y))
        {
            IgnoredOutsideArena++;
            _diagnostics?.OnRouted(insideArena: false);
            return;
        }

        ShotRequest request = _factory.Next(timestamp, x, y, presented.SnapshotId);
        LastRequest = request;
        Submitted++;
        _arena.Feedback.Flash(request.Sequence, x, y);
        _session.SubmitShot(request);
        if (_diagnostics is { } diagnostics)
        {
            diagnostics.OnRouted(insideArena: true);
            diagnostics.Shots.OnSubmitted(request.Sequence, timestamp, presented.Tick);
        }
    }
}
