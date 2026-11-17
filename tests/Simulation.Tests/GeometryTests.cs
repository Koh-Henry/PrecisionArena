using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Simulation.Tests;

public class GeometryTests
{
    [Theory]
    [InlineData(16, 8_192, 483_328, 32_768, 268_288)]
    [InlineData(32, 12_288, 479_232, 36_864, 264_192)]
    [InlineData(64, 20_480, 471_040, 45_056, 256_000)]
    public void Target_bounds_are_exact_for_each_radius(int radius, int minCx, int maxCx, int minCy, int maxCy)
    {
        var bounds = TargetBounds.For(radius);

        Assert.Equal((minCx, maxCx, minCy, maxCy), bounds);
    }

    private static readonly LogicalPoint Center = new(100_000, 100_000);
    private const int Radius = 32;
    private const int R = Radius * 256;

    [Fact]
    public void Centre_is_inside()
    {
        Assert.True(CircleHitTest.Contains(Center, Radius, Center));
    }

    [Theory]
    [InlineData(R, 0)]
    [InlineData(-R, 0)]
    [InlineData(0, R)]
    [InlineData(0, -R)]
    public void Point_exactly_on_the_edge_is_inside(int dx, int dy)
    {
        Assert.True(CircleHitTest.Contains(Center, Radius, new LogicalPoint(Center.X + dx, Center.Y + dy)));
    }

    [Theory]
    [InlineData(R + 1, 0)]
    [InlineData(-(R + 1), 0)]
    [InlineData(0, R + 1)]
    [InlineData(0, -(R + 1))]
    public void Point_one_subunit_outside_is_outside(int dx, int dy)
    {
        Assert.False(CircleHitTest.Contains(Center, Radius, new LogicalPoint(Center.X + dx, Center.Y + dy)));
    }

    [Fact]
    public void Diagonal_points_either_side_of_the_circle_are_classified_exactly()
    {
        // 5792^2 * 2 = 67,094,528 <= 8192^2 = 67,108,864 < 5793^2 * 2 = 67,117,698
        Assert.True(CircleHitTest.Contains(Center, Radius, new LogicalPoint(Center.X + 5_792, Center.Y + 5_792)));
        Assert.False(CircleHitTest.Contains(Center, Radius, new LogicalPoint(Center.X + 5_793, Center.Y + 5_793)));
    }

    [Fact]
    public void Extreme_coordinates_do_not_overflow()
    {
        var farCenter = new LogicalPoint(int.MaxValue, int.MaxValue);

        Assert.False(CircleHitTest.Contains(farCenter, Radius, new LogicalPoint(int.MinValue, int.MinValue)));
    }
}
