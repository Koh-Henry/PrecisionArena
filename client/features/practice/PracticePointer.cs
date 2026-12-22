using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>
/// The practice cursor. Captures the mouse, moves its own position by raw relative motion times the sensitivity, and
/// draws the chosen look (and trail) in arena logical units. Shots are fired at <see cref="Position"/>, never at the OS
/// pointer. Reads the clock first on every event; allocates nothing per event or per frame.
/// </summary>
public partial class PracticePointer : Node2D
{
    private readonly CursorTrail _trail = new();
    private VirtualCursor _cursor = null!;
    private ISessionClock _clock = null!;
    private ArenaView _arena = null!;
    private InputEvidenceTap? _tap;
    private ICursorLook _look = null!;
    private float _size;
    private bool _showTrail;
    private bool _captureOnReady;

    /// <summary>The cursor in arena logical units. Hides <see cref="Node2D.Position"/>: the node itself stays at the origin.</summary>
    public new Vector2 Position => new((float)_cursor.X, (float)_cursor.Y);

    /// <summary>True while this pointer holds the mouse captured.</summary>
    public bool Captured { get; private set; }

    /// <summary>The last mouse mode this pointer asked for. Headless Godot does not always report a mode it was given.</summary>
    public Input.MouseModeEnum RequestedMode { get; private set; } = Input.MouseModeEnum.Visible;

    public int TrailCount => _trail.Count;

    /// <summary>Resolves the look once; the settings are read when the screen is created.</summary>
    public void Init(PracticeSettings settings, ISessionClock clock, ArenaView arena, InputEvidenceTap? tap, bool captureOnReady = true)
    {
        _cursor = new VirtualCursor(settings.SensitivityHundredths);
        _clock = clock;
        _arena = arena;
        _tap = tap;
        _look = CursorLooks.Resolve(settings.CursorLook);
        _size = settings.CursorSize;
        _showTrail = settings.CursorTrail;
        _captureOnReady = captureOnReady;
    }

    public override void _Ready()
    {
        if (_captureOnReady) Capture();
        else Visible = false;
    }

    /// <summary>Capture only when the screen is ready to aim. A resumed round starts at the current Windows pointer.</summary>
    public void Capture()
    {
        if (Captured) return;

        StartFromViewport(GetViewport().GetMousePosition());
        Visible = true;
        Input.MouseMode = Input.MouseModeEnum.Captured;
        RequestedMode = Input.MouseModeEnum.Captured;
        Captured = true;
    }

    public override void _ExitTree() => Release();

    /// <summary>Starts the cursor where the OS pointer is, or at the centre when that is not inside the arena.</summary>
    public void StartFromViewport(Vector2 viewportPosition)
    {
        Vector2 local = _arena.GetGlobalTransformWithCanvas().AffineInverse() * viewportPosition;
        _cursor.StartAt(local.X, local.Y);
        QueueRedraw();
    }

    /// <summary>Test hook: puts the cursor at a point in arena units.</summary>
    public void Place(Vector2 logical)
    {
        _cursor.Place(logical.X, logical.Y);
        QueueRedraw();
    }

    /// <summary>Gives the Windows pointer back, where the drawn cursor was. Safe to call more than once.</summary>
    public void Release()
    {
        if (!Captured)
        {
            return;
        }

        Captured = false;
        Visible = false;
        _trail.Clear();
        Input.MouseMode = Input.MouseModeEnum.Visible;
        RequestedMode = Input.MouseModeEnum.Visible;
        if (IsInsideTree() && _arena.IsInsideTree())
        {
            GetViewport().WarpMouse(_arena.GetGlobalTransformWithCanvas() * Position);
        }
    }

    public override void _Input(InputEvent @event)
    {
        long now = _clock.NowMicroseconds;
        if (@event is InputEventMouseMotion motion && Captured)
        {
            _cursor.Move(motion.ScreenRelative.X, motion.ScreenRelative.Y);
            if (_showTrail)
            {
                _trail.Add(now, (float)_cursor.X, (float)_cursor.Y);
            }

            QueueRedraw();
        }

        _tap?.Observe(@event, now, Position);
    }

    public override void _Process(double delta)
    {
        // Age the trail out after the mouse stops, then stop redrawing.
        if (_trail.Count > 0)
        {
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        float pixel = 1f / GetViewport().GetScreenTransform().Scale.X;
        if (_showTrail)
        {
            long now = _clock.NowMicroseconds;
            _trail.Prune(now);
            for (int i = 0; i < _trail.Count; i++)
            {
                TrailPoint p = _trail[i];
                float fresh = 1f - Mathf.Clamp((now - p.TimestampUs) / (float)CursorTrail.WindowUs, 0f, 1f);
                _look.Draw(this, new Vector2(p.X, p.Y), _size * (0.6f + (0.4f * fresh)), pixel, 0.25f * fresh);
            }
        }

        _look.Draw(this, Position, _size, pixel, 1f);
    }
}
