using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class LaunchOptionsTests
{
    private static LaunchOptions Parse(params string[] args) => LaunchOptions.Parse(args);

    [Fact]
    public void Defaults_are_off_and_default_accumulation()
    {
        LaunchOptions options = Parse();
        Assert.Equal(DiagnosticsLevel.Off, options.Diagnostics);
        Assert.Equal(InputAccumulation.Default, options.Accumulation);
        Assert.False(options.M0Smoke);
        Assert.Empty(options.Warnings);
        Assert.Equal(options.Diagnostics, LaunchOptions.Default.Diagnostics);
    }

    [Theory]
    [InlineData("--diagnostics", DiagnosticsLevel.Timing)]
    [InlineData("--diagnostics=timing", DiagnosticsLevel.Timing)]
    [InlineData("--diagnostics=samples", DiagnosticsLevel.Samples)]
    public void Diagnostics_levels(string arg, DiagnosticsLevel expected)
    {
        LaunchOptions options = Parse(arg);
        Assert.Equal(expected, options.Diagnostics);
        Assert.Empty(options.Warnings);
    }

    [Theory]
    [InlineData("--input-accumulation=default", InputAccumulation.Default)]
    [InlineData("--input-accumulation=off-during-rounds", InputAccumulation.OffDuringRounds)]
    public void Accumulation_modes(string arg, InputAccumulation expected) => Assert.Equal(expected, Parse(arg).Accumulation);

    [Fact]
    public void M0_smoke_is_recognized_alongside_other_launch_options()
    {
        LaunchOptions options = Parse("--diagnostics", "--m0-smoke", "--input-accumulation=off-during-rounds");
        Assert.True(options.M0Smoke);
        Assert.Equal(DiagnosticsLevel.Timing, options.Diagnostics);
        Assert.Equal(InputAccumulation.OffDuringRounds, options.Accumulation);
        Assert.Empty(options.Warnings);
    }

    [Theory]
    [InlineData("--verbose", "unknown argument '--verbose'")]
    [InlineData("--m0-smoke=1", "unknown argument '--m0-smoke=1'")]
    [InlineData("--diagnostics=verbose", "malformed argument '--diagnostics=verbose'")]
    [InlineData("--diagnostics=", "malformed argument '--diagnostics='")]
    [InlineData("--input-accumulation", "malformed argument '--input-accumulation'")]
    [InlineData("--input-accumulation=off", "malformed argument '--input-accumulation=off'")]
    public void Bad_arguments_warn_and_are_ignored(string arg, string warning)
    {
        LaunchOptions options = Parse(arg);
        Assert.Equal(new[] { warning }, options.Warnings);
        Assert.False(options.M0Smoke);
        Assert.Equal(DiagnosticsLevel.Off, options.Diagnostics);
        Assert.Equal(InputAccumulation.Default, options.Accumulation);
    }

    [Fact]
    public void Duplicates_warn_and_the_first_wins()
    {
        LaunchOptions options = Parse("--diagnostics=samples", "--diagnostics", "--input-accumulation=off-during-rounds", "--input-accumulation=default", "--m0-smoke", "--m0-smoke");

        Assert.Equal(DiagnosticsLevel.Samples, options.Diagnostics);
        Assert.Equal(InputAccumulation.OffDuringRounds, options.Accumulation);
        Assert.True(options.M0Smoke);
        Assert.Equal(
            new[]
            {
                "duplicate argument '--diagnostics' (the first one is used)",
                "duplicate argument '--input-accumulation=default' (the first one is used)",
                "duplicate argument '--m0-smoke' (the first one is used)",
            },
            options.Warnings);
    }
}
