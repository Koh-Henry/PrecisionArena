using System.Collections.Generic;
using Godot;

namespace PrecisionArena.Client;

/// <summary>Builds the one Neon theme in code and merges it into the engine default theme once at startup (<see cref="Apply"/>), so every Control inherits it wherever it sits (even under a CanvasLayer or plain Node); screens pick roles with <c>ThemeTypeVariation</c>.</summary>
public static class NeonTheme
{
    public const string TitleLabel = "TitleLabel";
    public const string TitleGradientLabel = "TitleGradientLabel";
    public const string TitleGlow = "TitleGlow";
    public const string HeadingLabel = "HeadingLabel";
    public const string SectionLabel = "SectionLabel";
    public const string TableHeaderLabel = "TableHeaderLabel";
    public const string MutedLabel = "MutedLabel";
    public const string StatValue = "StatValue";
    public const string StatCaption = "StatCaption";
    public const string TimerLabel = "TimerLabel";
    public const string CountdownLabel = "CountdownLabel";
    public const string CountdownCaption = "CountdownCaption";
    public const string ScoreLabel = "ScoreLabel";
    public const string BadgeLabel = "BadgeLabel";
    public const string StripTitle = "StripTitle";
    public const string PrimaryButton = "PrimaryButton";
    public const string GlowPanel = "GlowPanel";
    public const string StripPanel = "StripPanel";
    public const string AbortedText = "AbortedText";
    public const string BestCard = "BestCard";
    public const string TableHeader = "TableHeader";
    public const string RowStripe = "RowStripe";

    /// <summary>Every type variation with its base type; the smoke test checks each one, so later additions are covered by listing them here.</summary>
    public static IReadOnlyList<(string Name, string Base)> Variations { get; } = new[]
    {
        (TitleLabel, "Label"),
        (TitleGradientLabel, "Label"),
        (TitleGlow, "Label"),
        (HeadingLabel, "Label"),
        (SectionLabel, "Label"),
        (TableHeaderLabel, "Label"),
        (MutedLabel, "Label"),
        (StatValue, "Label"),
        (StatCaption, "Label"),
        (TimerLabel, "Label"),
        (CountdownLabel, "Label"),
        (CountdownCaption, "Label"),
        (ScoreLabel, "Label"),
        (BadgeLabel, "Label"),
        (StripTitle, "Label"),
        (PrimaryButton, "Button"),
        (GlowPanel, "PanelContainer"),
        (StripPanel, "PanelContainer"),
        (AbortedText, "MutedLabel"),
        (BestCard, "PanelContainer"),
        (TableHeader, "PanelContainer"),
        (RowStripe, "PanelContainer"),
    };

    private static bool _applied;

    /// <summary>Merges the Neon theme into <see cref="ThemeDB.GetDefaultTheme"/> and sets the fallback font, once per process; later calls do nothing.</summary>
    public static void Apply()
    {
        if (_applied)
        {
            return;
        }

        _applied = true;
        Theme neon = Build();
        ThemeDB.GetDefaultTheme().MergeWith(neon);
        ThemeDB.FallbackFont = neon.DefaultFont;
        ThemeDB.FallbackFontSize = neon.DefaultFontSize;
    }

    public static Theme Build()
    {
        var theme = new Theme { DefaultFont = NeonFonts.Body(400), DefaultFontSize = 24 };
        AddLabels(theme);
        AddButtons(theme);
        AddPanels(theme);
        AddInputs(theme);
        AddPopupMenu(theme);
        AddScrollBars(theme);
        AddOtherControls(theme);
        return theme;
    }

    private static Color With(Color colour, float alpha) => new(colour, alpha);

    /// <summary>The opaque dark the translucent fill of a glowing box is composited onto.</summary>
    private static readonly Color GlowBase = new("14082A");

    /// <summary>A rounded box. A StyleBoxFlat draws its shadow under the whole box, so a box with a glow gets an opaque fill (the translucent tint composited onto <see cref="GlowBase"/>) and a zero shadow offset: the glow stays outside the border instead of tinting the interior.</summary>
    private static StyleBoxFlat Box(Color fill, Color border, int borderWidth, int radius, Color? shadow = null, int shadowSize = 0)
    {
        if (shadow is not null && fill.A < 1f)
        {
            fill = new Color(GlowBase.Lerp(new Color(fill, 1f), fill.A), 1f);
        }

        var box = new StyleBoxFlat { BgColor = fill, BorderColor = border, AntiAliasing = true };
        box.SetBorderWidthAll(borderWidth);
        box.SetCornerRadiusAll(radius);
        if (shadow is { } glow)
        {
            box.ShadowColor = glow;
            box.ShadowSize = shadowSize;
        }

        return box;
    }

    private static void Margins(StyleBox box, int horizontal, int vertical)
    {
        box.ContentMarginLeft = horizontal;
        box.ContentMarginRight = horizontal;
        box.ContentMarginTop = vertical;
        box.ContentMarginBottom = vertical;
    }

    private static void LabelStyle(Theme theme, string type, Font font, int size, Color colour, Color? glow = null, int glowSize = 8)
    {
        theme.SetFont("font", type, font);
        theme.SetFontSize("font_size", type, size);
        theme.SetColor("font_color", type, colour);
        if (glow is { } shadow)
        {
            theme.SetColor("font_shadow_color", type, shadow);
            theme.SetConstant("shadow_offset_x", type, 0);
            theme.SetConstant("shadow_offset_y", type, 0);
            theme.SetConstant("shadow_outline_size", type, glowSize);
        }
    }

    private static void AddLabels(Theme theme)
    {
        LabelStyle(theme, "Label", NeonFonts.Body(400), 24, NeonPalette.Text);

        theme.SetTypeVariation(TitleLabel, "Label");
        LabelStyle(theme, TitleLabel, NeonFonts.Display(900), 104, NeonPalette.Cyan, With(NeonPalette.Magenta, 0.55f), 10);

        // The gradient title is recoloured by a shader, so it has no shadow; the glow is a transparent-fill copy behind it.
        theme.SetTypeVariation(TitleGradientLabel, "Label");
        LabelStyle(theme, TitleGradientLabel, NeonFonts.Display(900), 104, NeonPalette.Cyan, Colors.Transparent, 0);  // explicit zeros: Label defaults to a 1 unit shadow offset
        theme.SetTypeVariation(TitleGlow, "Label");
        LabelStyle(theme, TitleGlow, NeonFonts.Display(900), 104, Colors.Transparent, With(NeonPalette.Magenta, 0.55f), 10);

        theme.SetTypeVariation(HeadingLabel, "Label");
        LabelStyle(theme, HeadingLabel, NeonFonts.Display(700), 56, NeonPalette.Cyan, With(NeonPalette.Cyan, 0.5f), 8);

        theme.SetTypeVariation(SectionLabel, "Label");
        LabelStyle(theme, SectionLabel, new FontVariation { BaseFont = NeonFonts.Display(500), SpacingGlyph = 5 }, 20, NeonPalette.Magenta);

        theme.SetTypeVariation(TableHeaderLabel, "Label");
        LabelStyle(theme, TableHeaderLabel, new FontVariation { BaseFont = NeonFonts.Display(500), SpacingGlyph = 2 }, 18, NeonPalette.Magenta);

        theme.SetTypeVariation(MutedLabel, "Label");
        LabelStyle(theme, MutedLabel, NeonFonts.Body(400), 22, NeonPalette.Muted);

        theme.SetTypeVariation(AbortedText, MutedLabel);
        LabelStyle(theme, AbortedText, NeonFonts.Body(400), 24, NeonPalette.Miss);

        theme.SetTypeVariation(StatValue, "Label");
        LabelStyle(theme, StatValue, NeonFonts.Display(500), 32, Colors.White, With(NeonPalette.Magenta, 0.6f), 6);

        theme.SetTypeVariation(StatCaption, "Label");
        LabelStyle(theme, StatCaption, NeonFonts.Body(400), 18, NeonPalette.Muted);

        theme.SetTypeVariation(TimerLabel, "Label");
        LabelStyle(theme, TimerLabel, NeonFonts.Display(700), 56, Colors.White, With(NeonPalette.Cyan, 0.6f), 8);

        theme.SetTypeVariation(CountdownLabel, "Label");
        LabelStyle(theme, CountdownLabel, NeonFonts.Display(900), 250, Colors.White, With(NeonPalette.Magenta, 0.6f), 10);

        theme.SetTypeVariation(CountdownCaption, "Label");
        LabelStyle(theme, CountdownCaption, NeonFonts.Display(500), 26, NeonPalette.Cyan);

        theme.SetTypeVariation(ScoreLabel, "Label");
        LabelStyle(theme, ScoreLabel, NeonFonts.Display(900), 115, Colors.White, With(NeonPalette.Magenta, 0.6f), 10);

        theme.SetTypeVariation(BadgeLabel, "Label");
        LabelStyle(theme, BadgeLabel, NeonFonts.Display(500), 22, NeonPalette.Cyan);
        StyleBoxFlat badge = Box(With(NeonPalette.Cyan, 0.06f), NeonPalette.Cyan, 2, 6, With(NeonPalette.Cyan, 0.4f), 8);
        Margins(badge, 19, 8);
        theme.SetStylebox("normal", BadgeLabel, badge);

        theme.SetTypeVariation(StripTitle, "Label");
        LabelStyle(theme, StripTitle, NeonFonts.Display(700), 24, NeonPalette.Cyan);
    }

    private static StyleBoxFlat ButtonBox(Color fill, Color border, Color shadow, int shadowSize)
    {
        StyleBoxFlat box = Box(fill, border, 2, 7, shadow, shadowSize);
        Margins(box, 29, 17);
        return box;
    }

    private static StyleBoxFlat FocusBox()
    {
        StyleBoxFlat focus = Box(Colors.Transparent, NeonPalette.Magenta, 2, 9);
        focus.SetExpandMarginAll(3);
        return focus;
    }

    private static void StyleButton(Theme theme, string type)
    {
        Color idle = With(Colors.White, 0.03f);
        theme.SetStylebox("normal", type, ButtonBox(idle, With(NeonPalette.Cyan, 0.55f), With(NeonPalette.Cyan, 0.25f), 6));
        theme.SetStylebox("hover", type, ButtonBox(idle, With(NeonPalette.Cyan, 0.9f), With(NeonPalette.Cyan, 0.45f), 10));
        StyleBoxFlat pressed = ButtonBox(idle, NeonPalette.Magenta, With(NeonPalette.Magenta, 0.6f), 14);
        theme.SetStylebox("pressed", type, pressed);
        theme.SetStylebox("hover_pressed", type, pressed);
        theme.SetStylebox("disabled", type, ButtonBox(idle, With(NeonPalette.Cyan, 0.55f * 0.4f), With(NeonPalette.Cyan, 0f), 0));
        theme.SetStylebox("focus", type, FocusBox());
        theme.SetFont("font", type, NeonFonts.Body(600));
        theme.SetFontSize("font_size", type, 28);
        theme.SetColor("font_color", type, NeonPalette.ButtonText);
        theme.SetColor("font_hover_color", type, Colors.White);
        theme.SetColor("font_pressed_color", type, Colors.White);
        theme.SetColor("font_hover_pressed_color", type, Colors.White);
        theme.SetColor("font_focus_color", type, NeonPalette.ButtonText);
        theme.SetColor("font_disabled_color", type, With(NeonPalette.ButtonText, 0.4f));
    }

    private const int PrimaryGlow = 12;
    private const int PrimarySize = 64;
    private const int PrimaryMargin = 20;
    private const int PrimaryRadius = 7;

    /// <summary>A 9-slice texture for the primary button: a rounded body (radius 7) with a cyan-to-magenta gradient across its stretchable middle, inside a baked soft outer glow ring that takes the colour of the nearer end.</summary>
    private static ImageTexture PrimaryTexture()
    {
        var image = Image.CreateEmpty(PrimarySize, PrimarySize, false, Image.Format.Rgba8);
        float half = (PrimarySize / 2f) - PrimaryGlow;
        float inner = half - PrimaryRadius;
        float centre = PrimarySize / 2f;
        for (int y = 0; y < PrimarySize; y++)
        {
            for (int x = 0; x < PrimarySize; x++)
            {
                // Signed distance to the rounded body: negative inside, positive outside.
                var q = new Vector2(Mathf.Abs(x + 0.5f - centre) - inner, Mathf.Abs(y + 0.5f - centre) - inner);
                float distance = new Vector2(Mathf.Max(q.X, 0f), Mathf.Max(q.Y, 0f)).Length() + Mathf.Min(Mathf.Max(q.X, q.Y), 0f) - PrimaryRadius;
                float cover = Mathf.Clamp(0.5f - distance, 0f, 1f);
                float falloff = Mathf.Clamp(1f - (Mathf.Max(distance, 0f) / PrimaryGlow), 0f, 1f);
                float glowAlpha = 0.55f * falloff * falloff;
                float t = Mathf.Clamp((x + 0.5f - PrimaryMargin) / (PrimarySize - (2 * PrimaryMargin)), 0f, 1f);
                Color body = NeonPalette.Cyan.Lerp(NeonPalette.Magenta, t);
                Color glow = NeonPalette.Cyan.Lerp(NeonPalette.Magenta, Mathf.Clamp((x + 0.5f) / PrimarySize, 0f, 1f));
                float alpha = cover + (glowAlpha * (1f - cover));
                if (alpha <= 0f)
                {
                    image.SetPixel(x, y, Colors.Transparent);
                    continue;
                }

                var rgb = new Color(
                    ((body.R * cover) + (glow.R * glowAlpha * (1f - cover))) / alpha,
                    ((body.G * cover) + (glow.G * glowAlpha * (1f - cover))) / alpha,
                    ((body.B * cover) + (glow.B * glowAlpha * (1f - cover))) / alpha,
                    alpha);
                image.SetPixel(x, y, rgb);
            }
        }

        return ImageTexture.CreateFromImage(image);
    }

    private static void AddButtons(Theme theme)
    {
        foreach (string type in new[] { "Button", "OptionButton", "MenuButton" })
        {
            StyleButton(theme, type);
        }

        theme.SetTypeVariation(PrimaryButton, "Button");
        ImageTexture gradient = PrimaryTexture();
        StyleBoxTexture Primary(Color modulate)
        {
            var box = new StyleBoxTexture { Texture = gradient, ModulateColor = modulate };
            box.SetTextureMarginAll(PrimaryMargin);
            box.SetExpandMarginAll(PrimaryGlow);  // the glow ring is drawn outside the control, so the content rect is unchanged
            Margins(box, 96, 21);
            return box;
        }

        theme.SetStylebox("normal", PrimaryButton, Primary(Colors.White));
        theme.SetStylebox("hover", PrimaryButton, Primary(new Color(1.18f, 1.18f, 1.18f)));
        theme.SetStylebox("pressed", PrimaryButton, Primary(new Color(0.8f, 0.8f, 0.8f)));
        theme.SetStylebox("hover_pressed", PrimaryButton, Primary(new Color(0.8f, 0.8f, 0.8f)));
        theme.SetStylebox("disabled", PrimaryButton, Primary(With(Colors.White, 0.4f)));
        theme.SetFont("font", PrimaryButton, NeonFonts.Display(700));
        theme.SetFontSize("font_size", PrimaryButton, 38);
        foreach (string colour in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color", "font_focus_color" })
        {
            theme.SetColor(colour, PrimaryButton, NeonPalette.PrimaryText);
        }

        theme.SetColor("font_disabled_color", PrimaryButton, With(NeonPalette.PrimaryText, 0.5f));

        // A check box draws only its icon and label, plus the focus ring; without these it would inherit the bordered Button boxes.
        var empty = new StyleBoxEmpty();
        foreach (string type in new[] { "CheckBox", "CheckButton" })
        {
            foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed", "disabled" })
            {
                theme.SetStylebox(state, type, empty);
            }

            theme.SetStylebox("focus", type, FocusBox());
            theme.SetFont("font", type, NeonFonts.Body(400));
            theme.SetFontSize("font_size", type, 24);
            theme.SetColor("font_color", type, NeonPalette.Text);
            theme.SetColor("font_hover_color", type, Colors.White);
            theme.SetColor("font_pressed_color", type, Colors.White);
            theme.SetColor("font_hover_pressed_color", type, Colors.White);
            theme.SetColor("font_focus_color", type, NeonPalette.Text);
            theme.SetColor("font_disabled_color", type, With(NeonPalette.Text, 0.4f));
            theme.SetConstant("h_separation", type, 14);
            theme.SetIcon("unchecked", type, BoxTexture(false, 1f));
            theme.SetIcon("checked", type, BoxTexture(true, 1f));
            theme.SetIcon("unchecked_disabled", type, BoxTexture(false, 0.4f));
            theme.SetIcon("checked_disabled", type, BoxTexture(true, 0.4f));
    
        }
    }

    private static void AddPanels(Theme theme)
    {
        StyleBoxFlat panel = Box(With(Colors.White, 0.035f), With(NeonPalette.Magenta, 0.35f), 1, 10);
        Margins(panel, 19, 14);
        theme.SetStylebox("panel", "PanelContainer", panel);

        theme.SetTypeVariation(GlowPanel, "PanelContainer");
        StyleBoxFlat glow = Box(With(Colors.White, 0.035f), With(NeonPalette.Magenta, 0.6f), 2, 12, With(NeonPalette.Magenta, 0.25f), 38);
        Margins(glow, 77, 42);
        theme.SetStylebox("panel", GlowPanel, glow);

        theme.SetTypeVariation(StripPanel, "PanelContainer");
        StyleBoxFlat strip = Box(NeonPalette.Strip, NeonPalette.Magenta, 0, 0, With(NeonPalette.Magenta, 0.35f), 8);
        strip.BorderWidthBottom = 2;
        strip.BgColor = NeonPalette.Strip;  // the spec's 92% fill stays translucent; its glow is below the strip, not under it
        strip.ShadowOffset = new Vector2(0, 4);  // the glow reaches 8 + 4 = 12 units below the strip
        Margins(strip, 38, 0);
        theme.SetStylebox("panel", StripPanel, strip);

        theme.SetTypeVariation(BestCard, "PanelContainer");
        StyleBoxFlat card = Box(With(NeonPalette.Cyan, 0.05f), With(NeonPalette.Cyan, 0.45f), 2, 8);
        Margins(card, 24, 10);
        theme.SetStylebox("panel", BestCard, card);

        theme.SetTypeVariation(TableHeader, "PanelContainer");
        StyleBoxFlat header = Box(With(NeonPalette.Magenta, 0.08f), Colors.Transparent, 0, 0);
        Margins(header, 24, 6);
        theme.SetStylebox("panel", TableHeader, header);

        theme.SetTypeVariation(RowStripe, "PanelContainer");
        StyleBoxFlat stripe = Box(With(Colors.White, 0.025f), Colors.Transparent, 0, 0);
        Margins(stripe, 24, 6);
        theme.SetStylebox("panel", RowStripe, stripe);
    }

    private static StyleBoxFlat Field(Color border)
    {
        StyleBoxFlat box = Box(With(Colors.White, 0.05f), border, 2, 7);
        Margins(box, 17, 10);
        return box;
    }

    private static StyleBoxFlat SliderBar(Color fill)
    {
        StyleBoxFlat bar = Box(fill, Colors.Transparent, 0, 3);
        bar.ContentMarginTop = 3;
        bar.ContentMarginBottom = 3;
        return bar;
    }

    private static void AddInputs(Theme theme)
    {
        theme.SetStylebox("normal", "LineEdit", Field(With(NeonPalette.Cyan, 0.55f)));
        theme.SetStylebox("focus", "LineEdit", Field(NeonPalette.Magenta));
        theme.SetStylebox("read_only", "LineEdit", Field(With(NeonPalette.Cyan, 0.25f)));
        theme.SetFont("font", "LineEdit", NeonFonts.Body(400));
        theme.SetFontSize("font_size", "LineEdit", 24);
        theme.SetColor("font_color", "LineEdit", NeonPalette.Text);
        theme.SetColor("font_selected_color", "LineEdit", NeonPalette.PrimaryText);
        theme.SetColor("font_uneditable_color", "LineEdit", NeonPalette.Muted);
        theme.SetColor("font_placeholder_color", "LineEdit", With(NeonPalette.Muted, 0.7f));
        theme.SetColor("caret_color", "LineEdit", NeonPalette.Cyan);
        theme.SetColor("selection_color", "LineEdit", With(NeonPalette.Cyan, 0.75f));

        // The slider track is as tall as its stylebox's minimum height: 3 + 3 content margin = 6.
        theme.SetStylebox("slider", "HSlider", SliderBar(With(NeonPalette.Cyan, 0.25f)));
        theme.SetStylebox("grabber_area", "HSlider", SliderBar(With(NeonPalette.Cyan, 0.7f)));
        theme.SetStylebox("grabber_area_highlight", "HSlider", SliderBar(With(NeonPalette.Cyan, 0.7f)));
        theme.SetIcon("grabber", "HSlider", DiscTexture(1f));
        theme.SetIcon("grabber_highlight", "HSlider", DiscTexture(1.25f));
        theme.SetIcon("grabber_disabled", "HSlider", DiscTexture(0.4f));
    }

    private static void AddPopupMenu(Theme theme)
    {
        StyleBoxFlat panel = Box(new Color("140024"), With(NeonPalette.Cyan, 0.55f), 2, 7, With(NeonPalette.Cyan, 0.25f), 8);
        Margins(panel, 8, 8);
        StyleBoxFlat hover = Box(With(NeonPalette.Cyan, 0.2f), Colors.Transparent, 0, 5);
        theme.SetStylebox("panel", "PopupMenu", panel);
        theme.SetStylebox("hover", "PopupMenu", hover);
        theme.SetStylebox("separator", "PopupMenu", new StyleBoxLine { Color = With(NeonPalette.Cyan, 0.3f), Thickness = 2 });
        theme.SetFont("font", "PopupMenu", NeonFonts.Body(400));
        theme.SetFontSize("font_size", "PopupMenu", 24);
        theme.SetFont("font_separator", "PopupMenu", NeonFonts.Body(400));
        theme.SetFontSize("font_separator_size", "PopupMenu", 20);
        theme.SetColor("font_color", "PopupMenu", NeonPalette.Text);
        theme.SetColor("font_hover_color", "PopupMenu", Colors.White);
        theme.SetColor("font_disabled_color", "PopupMenu", With(NeonPalette.Text, 0.4f));
        theme.SetConstant("v_separation", "PopupMenu", 8);
        theme.SetConstant("item_start_padding", "PopupMenu", 10);
        theme.SetConstant("item_end_padding", "PopupMenu", 10);
    }

    /// <summary>Classes the game shows that the default theme styles itself (class entries beat base-type entries), so they are set here explicitly.</summary>
    private static void AddOtherControls(Theme theme)
    {
        theme.SetFont("font", "ItemList", NeonFonts.Body(400));
        theme.SetFontSize("font_size", "ItemList", 22);
        theme.SetColor("font_color", "ItemList", NeonPalette.Text);
        theme.SetColor("font_selected_color", "ItemList", Colors.White);
        theme.SetStylebox("panel", "ItemList", Box(With(Colors.White, 0.03f), With(NeonPalette.Cyan, 0.3f), 1, 6));
        theme.SetStylebox("selected", "ItemList", Box(With(NeonPalette.Cyan, 0.2f), Colors.Transparent, 0, 5));
        theme.SetStylebox("selected_focus", "ItemList", Box(With(NeonPalette.Cyan, 0.25f), NeonPalette.Magenta, 2, 5));
        theme.SetStylebox("cursor", "ItemList", Box(Colors.Transparent, NeonPalette.Magenta, 2, 5));
        theme.SetStylebox("cursor_unfocused", "ItemList", Box(Colors.Transparent, With(NeonPalette.Magenta, 0.4f), 1, 5));
        theme.SetFont("font", "Tree", NeonFonts.Body(400));
        theme.SetFontSize("font_size", "Tree", 22);
        theme.SetFont("title_button_font", "Tree", NeonFonts.Body(600));
        theme.SetFontSize("title_button_font_size", "Tree", 22);
        theme.SetColor("font_color", "Tree", NeonPalette.Text);
        theme.SetFont("font", "TooltipLabel", NeonFonts.Body(400));
        theme.SetFontSize("font_size", "TooltipLabel", 20);
        theme.SetColor("font_color", "TooltipLabel", NeonPalette.Text);
    }

    private static StyleBoxFlat ScrollBox(Color fill)
    {
        StyleBoxFlat box = Box(fill, Colors.Transparent, 0, 5);
        Margins(box, 5, 5);
        return box;
    }

    private static void AddScrollBars(Theme theme)
    {
        foreach (string type in new[] { "VScrollBar", "HScrollBar" })
        {
            theme.SetStylebox("scroll", type, ScrollBox(With(Colors.White, 0.05f)));
            theme.SetStylebox("scroll_focus", type, ScrollBox(With(Colors.White, 0.08f)));
            theme.SetStylebox("grabber", type, ScrollBox(With(NeonPalette.Cyan, 0.55f)));
            theme.SetStylebox("grabber_highlight", type, ScrollBox(With(NeonPalette.Cyan, 0.85f)));
            theme.SetStylebox("grabber_pressed", type, ScrollBox(NeonPalette.Magenta));
        }
    }

    /// <summary>An antialiased cyan disc, 18 logical units across: brighter above 1, faded below.</summary>
    private static ImageTexture DiscTexture(float brightness)
    {
        const int Size = 18;
        var image = Image.CreateEmpty(Size, Size, false, Image.Format.Rgba8);
        Color colour = brightness > 1f
            ? NeonPalette.Cyan.Lerp(Colors.White, brightness - 1f)
            : With(NeonPalette.Cyan, brightness);
        float radius = Size / 2f;
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                float distance = new Vector2(x + 0.5f - radius, y + 0.5f - radius).Length();
                float cover = Mathf.Clamp(radius - distance, 0f, 1f);
                image.SetPixel(x, y, With(colour, colour.A * cover));
            }
        }

        return ImageTexture.CreateFromImage(image);
    }

    /// <summary>A 22 unit outlined cyan square; filled when <paramref name="filled"/>.</summary>
    private static ImageTexture BoxTexture(bool filled, float alpha)
    {
        const int Size = 22;
        const int Border = 2;
        var image = Image.CreateEmpty(Size, Size, false, Image.Format.Rgba8);
        Color edge = With(NeonPalette.Cyan, alpha);
        Color fill = With(NeonPalette.Cyan, alpha * 0.9f);
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                bool onEdge = x < Border || y < Border || x >= Size - Border || y >= Size - Border;
                bool inside = x >= Border + 3 && y >= Border + 3 && x < Size - Border - 3 && y < Size - Border - 3;
                image.SetPixel(x, y, onEdge ? edge : (filled && inside ? fill : Colors.Transparent));
            }
        }

        return ImageTexture.CreateFromImage(image);
    }
}
