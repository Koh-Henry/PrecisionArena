using System;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class VirtualCursorTests
{
    [Fact]
    public void StartAt_accepts_the_arena_and_falls_back_to_the_centre()
    {
        var c = new VirtualCursor(100);
        c.StartAt(100, 200);
        Assert.Equal((100.0, 200.0), (c.X, c.Y));
        foreach ((double x, double y) in new[] { (-5.0, 300.0), (1920.0, 500.0), (double.NaN, 1.0) })
        {
            c.StartAt(x, y);
            Assert.Equal((960.0, 588.0), (c.X, c.Y));
        }
    }

    [Fact]
    public void StartAt_clamps_a_pointer_on_the_far_edge_so_the_first_shot_quantizes()
    {
        var c = new VirtualCursor(100);
        c.StartAt(1919.999, 1079.999);
        Assert.Equal((VirtualCursor.MaxX, VirtualCursor.MaxY), (c.X, c.Y));
        Assert.True(ArenaQuantizer.TryQuantize(c.X, c.Y, out int qx, out int qy));
        Assert.Equal((491519, 276479), (qx, qy));
    }

    [Fact]
    public void Move_scales_by_sensitivity()
    {
        var c = new VirtualCursor(150);
        c.StartAt(100, 200);
        c.Move(10, -4);
        Assert.Equal((115.0, 194.0), (c.X, c.Y));
    }

    [Fact]
    public void Move_clamps_to_the_arena_and_the_far_corner_quantizes()
    {
        var c = new VirtualCursor(100);
        c.Move(1e6, 1e6);
        Assert.Equal((VirtualCursor.MaxX, VirtualCursor.MaxY), (c.X, c.Y));
        Assert.True(ArenaQuantizer.TryQuantize(c.X, c.Y, out int qx, out int qy));
        Assert.Equal((491519, 276479), (qx, qy));
        c.Move(-1e6, -1e6);
        Assert.Equal((0.0, 0.0), (c.X, c.Y));
    }

    [Fact]
    public void Non_finite_motion_changes_nothing()
    {
        var c = new VirtualCursor(100);
        c.StartAt(10, 20);
        c.Move(double.NaN, 5);
        c.Move(5, double.PositiveInfinity);
        Assert.Equal((10.0, 20.0), (c.X, c.Y));
    }

    [Fact]
    public void The_hud_band_is_reachable_but_not_quantizable()
    {
        var c = new VirtualCursor(100);
        c.Place(500, 40);
        Assert.Equal((500.0, 40.0), (c.X, c.Y));
        Assert.False(ArenaQuantizer.TryQuantize(c.X, c.Y, out _, out _));
        c.Place(double.NaN, 1);
        Assert.Equal((500.0, 40.0), (c.X, c.Y));
    }
}

public class CursorTrailTests
{
    [Fact]
    public void Count_is_bounded_and_newest_is_last()
    {
        var t = new CursorTrail();
        for (int i = 0; i < 10_000; i++) { t.Add(i, i, i); }
        Assert.Equal(CursorTrail.Capacity, t.Count);
        Assert.Equal(9_999, t[t.Count - 1].TimestampUs);
        Assert.Equal(10_000 - CursorTrail.Capacity, t[0].TimestampUs);
    }

    [Fact]
    public void Prune_drops_points_older_than_the_window()
    {
        var t = new CursorTrail();
        t.Add(0, 0, 0);
        t.Add(50_000, 1, 1);
        t.Add(130_000, 2, 2);
        t.Prune(130_000 + 1);
        Assert.Equal(2, t.Count);
        Assert.Equal(50_000, t[0].TimestampUs);
        t.Prune(1_000_000);
        Assert.Equal(0, t.Count);
        t.Add(1, 1, 1);
        t.Clear();
        Assert.Equal(0, t.Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => t[0]);
    }

    [Fact]
    public void Add_and_prune_do_not_allocate()
    {
        var t = new CursorTrail();
        for (int i = 0; i < 500; i++) { t.Add(i * 125L, i, i); t.Prune(i * 125L); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1_000; i++) { t.Add(100_000 + i * 125L, i, i); t.Prune(100_000 + i * 125L); _ = t[0]; }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
