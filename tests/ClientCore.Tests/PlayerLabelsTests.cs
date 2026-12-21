using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public sealed class PlayerLabelsTests
{
    [Fact]
    public void Unknown_names_are_bounded_and_literal()
    {
        Assert.Equal("Player · 4821", PlayerLabels.For(14821, null));
        Assert.Equal("Player · 0007", PlayerLabels.For(7, ""));
        Assert.Equal("Player · 0007", PlayerLabels.For(7, " [unknown] "));
        Assert.Equal("Player · 0007", PlayerLabels.For(7, "\t [Un\u202eknown]\n"));
        Assert.Equal("Player · 1615", PlayerLabels.For(ulong.MaxValue, "\n \0\u2029"));
        Assert.Equal("[b]AB", PlayerLabels.For(7, "[b]A\n\tB"));
    }

    [Fact]
    public void Controls_and_malformed_text_cannot_split_or_reorder_the_label()
    {
        const string controls = "\0\r\n\u007f\u0085\u2028\u2029\u061c\u200e\u200f"
            + "\u202a\u202b\u202c\u202d\u202e\u2066\u2067\u2068\u2069";
        Assert.Equal("AB", PlayerLabels.For(7, $"  A{controls}B   "));
        Assert.Equal("Zoë 👩‍🚀", PlayerLabels.For(7, "\ud800Zoë 👩‍🚀\udfff"));
    }
}
