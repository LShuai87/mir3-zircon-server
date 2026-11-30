using System;
using System.Drawing;
using Client.Models;

internal static class MovementOffsetTests
{
    private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(600);
    private static int _checks;

    private static Point Offset(int dx, int dy, int distance, int elapsedMs, bool reversed = false)
        => MovementOffset.Compute(dx, dy, distance, 48, 32, TimeSpan.FromMilliseconds(elapsedMs), Duration, reversed);

    private static void Expect(Point expected, Point actual, string label)
    {
        if (actual != expected) throw new InvalidOperationException(label + ": expected " + expected + ", got " + actual);
        _checks++;
    }

    private static void DirectionsAndMonotonicity()
    {
        var directions = new[]
        {
            new { X =  0, Y = -1, Walk = new Point(  0,  32) }, // Up
            new { X =  1, Y = -1, Walk = new Point(-48,  32) }, // UpRight
            new { X =  1, Y =  0, Walk = new Point(-48,   0) }, // Right
            new { X =  1, Y =  1, Walk = new Point(-48, -32) }, // DownRight
            new { X =  0, Y =  1, Walk = new Point(  0, -32) }, // Down
            new { X = -1, Y =  1, Walk = new Point( 48, -32) }, // DownLeft
            new { X = -1, Y =  0, Walk = new Point( 48,   0) }, // Left
            new { X = -1, Y = -1, Walk = new Point( 48,  32) }, // UpLeft
        };
        foreach (var direction in directions)
        {
            for (int distance = 1; distance <= 2; distance++)
            {
                Point start = new Point(direction.Walk.X * distance, direction.Walk.Y * distance);
                Expect(start, Offset(direction.X, direction.Y, distance, 0), "direction and full distance");
                Expect(new Point(start.X / 2, start.Y / 2), Offset(direction.X, direction.Y, distance, 300), "midpoint");
                Expect(new Point(-start.X / 2, -start.Y / 2), Offset(direction.X, direction.Y, distance, 300, true), "reversed");
                Expect(Point.Empty, Offset(direction.X, direction.Y, distance, 600), "end");

                Point previous = start;
                for (int ms = 1; ms <= 600; ms++)
                {
                    Point current = Offset(direction.X, direction.Y, distance, ms);
                    if (Math.Abs(current.X) > Math.Abs(previous.X) || Math.Abs(current.Y) > Math.Abs(previous.Y))
                        throw new InvalidOperationException("Offset moved away from zero at " + ms + " ms.");
                    previous = current;
                }
                _checks++;
            }
        }
    }

    public static void Main()
    {
        DirectionsAndMonotonicity();
        Expect(new Point(-96, 0), Offset(1, 0, 2, -1), "negative elapsed clamps to start");
        Expect(Point.Empty, Offset(1, 0, 2, 5000), "elapsed beyond the end");
        Expect(Point.Empty, MovementOffset.Compute(1, 0, 2, 48, 32, TimeSpan.Zero, TimeSpan.Zero, false), "zero duration");
        Expect(Point.Empty, MovementOffset.Compute(1, 0, 2, 48, 32, TimeSpan.Zero, TimeSpan.FromTicks(-1), true), "negative duration");
        Expect(Point.Empty, Offset(1, 1, 0, 100), "zero distance");
        Expect(Point.Empty, MovementOffset.Compute(1, 1, 2, 48, 32, TimeSpan.MaxValue, Duration, false), "large elapsed");
        Expect(new Point(-16, 0), Offset(1, 0, 2, 500), "exact pixel boundary");
        Expect(new Point(-47, 0), Offset(1, 0, 1, 1), "no even-pixel quantization");
        Expect(new Point(47, 0), Offset(-1, 0, 1, 1), "symmetric truncation");
        Expect(Point.Empty, Offset(1, 1, 1, 599), "subpixel residual truncates toward zero");
        Expect(new Point(-72, 0), Offset(1, 0, 2, 150), "normal speed after 150 ms");
        Expect(new Point(-48, 0), Offset(1, 0, 2, 2 * 150), "caller-supplied double-speed elapsed");

        var end = new Point(240, 128);
        var nextEnd = new Point(240, 192);
        Point oldEndOffset = Offset(1, 0, 2, 600);
        Point newStartOffset = Offset(0, 1, 2, 0);
        Expect(new Point(end.X + oldEndOffset.X, end.Y + oldEndOffset.Y),
               new Point(nextEnd.X + newStartOffset.X, nextEnd.Y + newStartOffset.Y), "continuous segments when turning");
        Console.WriteLine("MovementOffset: PASS ({0} checks).", _checks);
    }
}
