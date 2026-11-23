using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>The chosen cursor look, size and trail over a sample target. While the mouse is over it the pointer is hidden and the preview cursor follows it; otherwise it rests on the target.</summary>
public partial class CursorPreview : Control
{
    private const float DrawScale = 0.75f;
    private static readonly Color Background = new("0B0013");
    private static readonly Color BorderColour = new(NeonPalette.Magenta, 0.5f);
    private static readonly Color TargetFill = NeonPalette.Target;
    private readonly CursorTrail _trail = new();
    private ICursorLook _look = CursorLooks.Resolve(CursorLooks.DefaultId);
    private int _size = PracticeSettings.DefaultCursorSize;
    private bool _showTrail;
    private Vector2 _position;

    public CursorPreview()
    {
        CustomMinimumSize = new Vector2(250, 64);
        MouseFilter = MouseFilterEnum.Stop;
        _position = CustomMinimumSize / 2f;
    }

    /// <summary>True while this preview has the mouse pointer hidden.</summary>
    public bool HidingMouse { get; private set; }

    public override void _Ready()
    {
        MouseEntered += OnMouseEntered;
        MouseExited += OnMouseExited;
    }

    /// <summary>Resolves the look once per change, never per frame.</summary>
    public void SetAppearance(string lookId, int size, bool trail)
    {
        _look = CursorLooks.Resolve(lookId);
        _size = size;
        _showTrail = trail;
        _trail.Clear();
        QueueRedraw();
    }

    public void OnMouseEntered()
    {
        HidingMouse = true;
        Input.MouseMode = Input.MouseModeEnum.Hidden;
    }

    public void OnMouseExited()
    {
        Release();
        _position = Size / 2f;
        _trail.Clear();
        QueueRedraw();
    }

    public override void _ExitTree() => Release();

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusOut || what == NotificationWMWindowFocusOut)
        {
            Release();
        }
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is not InputEventMouseMotion motion)
        {
            return;
        }

        _position = motion.Position;
        if (_showTrail)
        {
            _trail.Add((long)Time.GetTicksUsec(), _position.X, _position.Y);
        }

        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        // Age the trail out once the mouse stops, then stop redrawing.
        if (_trail.Count > 0)
        {
            _trail.Prune((long)Time.GetTicksUsec());
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), Background);
        DrawRect(new Rect2(Vector2.One, Size - (Vector2.One * 2f)), BorderColour, filled: false, width: 2f);
        Vector2 centre = Size / 2f;
        DrawCircle(centre, 22f, TargetFill);
        DrawArc(centre, 22f, 0f, Mathf.Tau, 48, Colors.White, 2f);

        float diameter = _size * DrawScale;
        if (_showTrail)
        {
            long now = (long)Time.GetTicksUsec();
            for (int i = 0; i < _trail.Count; i++)
            {
                TrailPoint p = _trail[i];
                float fresh = 1f - Mathf.Clamp((now - p.TimestampUs) / (float)CursorTrail.WindowUs, 0f, 1f);
                _look.Draw(this, new Vector2(p.X, p.Y), diameter * (0.6f + 0.4f * fresh), 1f, 0.25f * fresh);
            }
        }

        _look.Draw(this, _position, diameter, 1f, 1f);
    }

    private void Release()
    {
        if (HidingMouse)
        {
            HidingMouse = false;
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }
    }
}
