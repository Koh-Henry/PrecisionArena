using System;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Shows the chosen look as the Windows hardware pointer in menus (no lag, no trail, at most 128 px). Never throws; any failure falls back to the system arrow.</summary>
public partial class MenuPointer : Node
{
    private const int MaxPixels = 128;
    private const int MinPixels = 8;
    private readonly CustomCursorImage? _custom;
    private int _generation;
    private SubViewport? _viewport;

    public MenuPointer()
    {
    }

    public MenuPointer(CustomCursorImage custom)
    {
        _custom = custom;
    }

    /// <summary>The resolved look id last applied, whether or not the OS accepted the image.</summary>
    public string? AppliedLookId { get; private set; }

    /// <summary>True when a custom hardware pointer image is currently set.</summary>
    public bool HardwareImageSet { get; private set; }

    public override void _ExitTree() => DisposeViewport();

    public void Apply(PracticeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        int generation = ++_generation;
        try
        {
            DisposeViewport();
            ICursorLook look = CursorLooks.Resolve(settings.CursorLook);
            AppliedLookId = look.Id;
            Vector2I window = GetWindow().Size;
            float arenaScale = Mathf.Min(window.X / 1920f, window.Y / 1080f);
            int pixels = Math.Min(MaxPixels, Math.Max(MinPixels, (int)MathF.Round(settings.CursorSize * arenaScale)));

            if (look is CustomImageLook && _custom?.Image is { } source)
            {
                SetPointer(FitCentered(source, pixels), pixels);
                return;
            }

            RenderLook(look, pixels, generation);
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    /// <summary>Scales the image so its longer side is <paramref name="pixels"/> and centres it on a transparent square, like <see cref="CustomImageLook"/> draws it.</summary>
    public static Image FitCentered(Image source, int pixels)
    {
        float scale = (float)pixels / Math.Max(source.GetWidth(), source.GetHeight());
        int width = Math.Clamp((int)MathF.Round(source.GetWidth() * scale), 1, pixels);
        int height = Math.Clamp((int)MathF.Round(source.GetHeight() * scale), 1, pixels);
        var scaled = (Image)source.Duplicate();
        scaled.Convert(Image.Format.Rgba8);
        scaled.Resize(width, height, Image.Interpolation.Lanczos);
        Image canvas = Image.CreateEmpty(pixels, pixels, false, Image.Format.Rgba8);
        canvas.BlitRect(scaled, new Rect2I(0, 0, width, height), new Vector2I((pixels - width) / 2, (pixels - height) / 2));
        return canvas;
    }

    private async void RenderLook(ICursorLook look, int pixels, int generation)
    {
        try
        {
            _viewport = new SubViewport
            {
                Size = new Vector2I(pixels, pixels),
                TransparentBg = true,
                RenderTargetUpdateMode = SubViewport.UpdateMode.Once,
            };
            _viewport.AddChild(new LookCanvas(look, pixels));
            AddChild(_viewport);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            if (!IsInstanceValid(this) || generation != _generation || _viewport is null)
            {
                return;
            }

            Image? image = _viewport.GetTexture()?.GetImage();
            DisposeViewport();
            if (image is null || image.IsEmpty())
            {
                ClearPointer();
                return;
            }

            image.Convert(Image.Format.Rgba8);
            SetPointer(image, pixels);
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    private void SetPointer(Image image, int pixels)
    {
        Input.SetCustomMouseCursor(ImageTexture.CreateFromImage(image), Input.CursorShape.Arrow, new Vector2(pixels / 2f, pixels / 2f));
        HardwareImageSet = true;
    }

    private void ClearPointer()
    {
        Input.SetCustomMouseCursor(null);
        HardwareImageSet = false;
    }

    private void Fail(Exception ex)
    {
        GD.PushWarning("Menu pointer fell back to the system arrow: " + ex.Message);
        DisposeViewport();
        try
        {
            ClearPointer();
        }
        catch (Exception)
        {
            HardwareImageSet = false;
        }
    }

    private void DisposeViewport()
    {
        if (_viewport is { } viewport && IsInstanceValid(viewport))
        {
            viewport.QueueFree();
        }

        _viewport = null;
    }

    private sealed partial class LookCanvas : Node2D
    {
        private readonly ICursorLook _look;
        private readonly int _pixels;

        public LookCanvas(ICursorLook look, int pixels)
        {
            _look = look;
            _pixels = pixels;
        }

        public override void _Draw() => _look.Draw(this, new Vector2(_pixels / 2f, _pixels / 2f), _pixels, 1f, 1f);
    }
}
