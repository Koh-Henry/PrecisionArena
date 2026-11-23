using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>
/// Diagnostics at the timing level and above: per frame, the interval (session clock) and Godot's process time, plus the
/// renderer's measured CPU/GPU time where it reports one. <c>RenderingServer.FramePostDraw</c> closes decided shots: it marks
/// render submission, not presentation.
/// </summary>
public partial class FrameProbe : Node
{
    private RoundDiagnostics _diagnostics = null!;
    private ISessionClock _clock = null!;
    private Rid _viewport;

    public void Init(RoundDiagnostics diagnostics, ISessionClock clock)
    {
        _diagnostics = diagnostics;
        _clock = clock;
    }

    public override void _Ready()
    {
        // Before the session controller (-10), so the interval is taken at the start of the frame's processing.
        ProcessPriority = -20;
        _viewport = GetViewport().GetViewportRid();
        RenderingServer.ViewportSetMeasureRenderTime(_viewport, true);
        RenderingServer.FramePostDraw += OnFramePostDraw;
    }

    public override void _ExitTree()
    {
        RenderingServer.FramePostDraw -= OnFramePostDraw;
        RenderingServer.ViewportSetMeasureRenderTime(_viewport, false);
    }

    public override void _Process(double delta)
    {
        long now = _clock.NowMicroseconds;
        _diagnostics.OnFrame(now, (long)(Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1_000_000));
        _diagnostics.OnRenderTimes(
            (long)(RenderingServer.ViewportGetMeasuredRenderTimeCpu(_viewport) * 1_000),
            (long)(RenderingServer.ViewportGetMeasuredRenderTimeGpu(_viewport) * 1_000));
    }

    private void OnFramePostDraw() => _diagnostics.Shots.OnPostDraw(_clock.NowMicroseconds);
}
