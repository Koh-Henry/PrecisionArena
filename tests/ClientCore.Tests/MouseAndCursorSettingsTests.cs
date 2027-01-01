using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class MouseAndCursorSettingsTests
{
    private static readonly IReadOnlySet<string> Known = new HashSet<string> { "ring", "glow" };

    [Fact]
    public void New_defaults()
    {
        PracticeSettings d = PracticeSettings.Defaults;
        Assert.Equal((100, "ring", 40, false), (d.SensitivityHundredths, d.CursorLook, d.CursorSize, d.CursorTrail));
    }

    [Theory, InlineData(9, 100), InlineData(501, 100), InlineData(10, 10), InlineData(500, 500)]
    public void Sensitivity_out_of_range_resets(int value, int expected)
    {
        (PracticeSettings s, var reset) = (PracticeSettings.Defaults with { SensitivityHundredths = value }).Normalize(Known);
        Assert.Equal(expected, s.SensitivityHundredths);
        Assert.Equal(value != expected, reset.Contains("SensitivityHundredths"));
    }

    [Theory, InlineData(37, 40), InlineData(12, 40), InlineData(100, 40), InlineData(96, 96), InlineData(16, 16)]
    public void Cursor_size_must_be_on_the_step_grid(int value, int expected)
    {
        (PracticeSettings s, var reset) = (PracticeSettings.Defaults with { CursorSize = value }).Normalize(Known);
        Assert.Equal(expected, s.CursorSize);
        Assert.Equal(value != expected, reset.Contains("CursorSize"));
    }

    [Fact]
    public void Unknown_or_hostile_look_ids_reset_to_ring()
    {
        foreach (string bad in new[] { "../x", "", "nope" })
        {
            (PracticeSettings s, var reset) = (PracticeSettings.Defaults with { CursorLook = bad }).Normalize(Known);
            Assert.Equal("ring", s.CursorLook);
            Assert.Contains("CursorLook", reset);
        }

        (PracticeSettings kept, var none) = (PracticeSettings.Defaults with { CursorLook = "glow" }).Normalize(Known);
        Assert.Equal("glow", kept.CursorLook);
        Assert.DoesNotContain("CursorLook", none);
    }

    [Theory]
    [InlineData("1.234", 123)]
    [InlineData("1.00499", 100)]
    [InlineData("1.005", 101)]
    [InlineData("0.105", 11)]
    [InlineData(" 2.675e0 ", 268)]
    [InlineData("0.05", 10)]
    [InlineData("9", 500)]
    [InlineData("2.5", 250)]
    [InlineData("1e300", 500)]
    [InlineData("-1e300", 10)]
    [InlineData("1e-300", 10)]
    [InlineData("1e309", null)]
    [InlineData("abc", null)]
    [InlineData("NaN", null)]
    [InlineData("-Infinity", null)]
    [InlineData("1,5", null)]
    public void ParseSensitivity_clamps_and_rounds(string text, int? expected) => Assert.Equal(expected, PracticeSettings.ParseSensitivity(text));

    [Fact]
    public void FormatSensitivity_has_two_decimals()
    {
        Assert.Equal("1.00", PracticeSettings.FormatSensitivity(100));
        Assert.Equal("1.23", PracticeSettings.FormatSensitivity(123));
        Assert.Equal(1.5, (PracticeSettings.Defaults with { SensitivityHundredths = 150 }).Sensitivity);
    }

    [Fact]
    public void Chaos_custom_label_ignores_lifetime()
    {
        Assert.Equal("Custom practice: radius 40, until hit", (PracticeSettings.Defaults with { TargetRadius = 40 }).CustomLabel(PracticeMode.Chaos));
        Assert.Null((PracticeSettings.Defaults with { LifetimeTicks = 300 }).CustomLabel(PracticeMode.Chaos));
        Assert.StartsWith("Custom practice: radius 32, lifetime 2.50 s", (PracticeSettings.Defaults with { LifetimeTicks = 300 }).CustomLabel(PracticeMode.Static));
        Assert.Null(PracticeSettings.Defaults.CustomLabel(PracticeMode.Static));
    }
}

public class CustomCursorImageRulesTests
{
    private static byte[] PngHeader(int w, int h)
    {
        var b = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
        b[16] = (byte)(w >> 24); b[17] = (byte)(w >> 16); b[18] = (byte)(w >> 8); b[19] = (byte)w;
        b[20] = (byte)(h >> 24); b[21] = (byte)(h >> 16); b[22] = (byte)(h >> 8); b[23] = (byte)h;
        return b;
    }

    [Fact]
    public void A_64_by_64_png_passes()
    {
        Assert.Null(CustomCursorImageRules.CheckPng(PngHeader(64, 64)));
        Assert.True(CustomCursorImageRules.TryReadPngSize(PngHeader(64, 32), out int w, out int h));
        Assert.Equal((64, 32), (w, h));
    }

    [Theory, InlineData(20000, 20000), InlineData(8, 8), InlineData(513, 16), InlineData(16, 513), InlineData(0, 64)]
    public void Bad_sizes_fail_from_the_header_alone(int w, int h)
    {
        using var input = new MemoryStream(PngHeader(w, h));
        Assert.Equal("The image must be 16 to 512 pixels on each side.", CustomCursorImageRules.ReadForDecode(input, out byte[] bytes));
        Assert.Empty(bytes);
    }

    [Fact]
    public void Huge_declared_sizes_do_not_overflow()
    {
        byte[] data = PngHeader(0, 0);
        for (int i = 16; i < 24; i++) { data[i] = 0xFF; }
        Assert.Equal("The image must be 16 to 512 pixels on each side.", CustomCursorImageRules.CheckPng(data));
    }

    [Fact]
    public void Non_png_data_fails()
    {
        const string message = "The file is not a PNG image.";
        Assert.Equal(message, CustomCursorImageRules.CheckPng("GIF89a0123456789012345678901"u8));
        Assert.Equal(message, CustomCursorImageRules.CheckPng(new byte[10]));
        byte[] noIhdr = PngHeader(64, 64);
        noIhdr[12] = (byte)'X';
        Assert.Equal(message, CustomCursorImageRules.CheckPng(noIhdr));
        byte[] badLength = PngHeader(64, 64);
        badLength[11] = 0x0C;
        Assert.Equal(message, CustomCursorImageRules.CheckPng(badLength));
    }

    [Fact]
    public void Oversized_cursor_is_refused_before_reading_any_bytes()
    {
        using var input = new MemoryStream(new byte[1_048_577]);
        Assert.Equal("The image is larger than 1 MiB.", CustomCursorImageRules.ReadForDecode(input, out byte[] bytes));
        Assert.Empty(bytes);
        Assert.Equal(0, input.Position);
    }

    [Fact]
    public void A_file_at_the_limit_with_a_valid_header_returns_its_original_bytes_for_decoding()
    {
        byte[] png = new byte[1_048_576];
        PngHeader(64, 64).CopyTo(png, 0);
        png[^1] = 123;
        using var input = new MemoryStream(png);
        Assert.Null(CustomCursorImageRules.ReadForDecode(input, out byte[] bytes));
        Assert.Equal(png, bytes);
    }
}
