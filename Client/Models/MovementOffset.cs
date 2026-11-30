using System;
using System.Drawing;

namespace Client.Models
{
    internal static class MovementOffset
    {
        // dx and dy are the grid direction (-1, 0, 1). The logical position
        // is already at the destination, so the offset points back to the start.
        internal static Point Compute(int dx, int dy, int distance, int cellWidth, int cellHeight,
                                      TimeSpan elapsed, TimeSpan duration, bool reversed)
        {
            if (duration <= TimeSpan.Zero || elapsed >= duration) return Point.Empty;

            // Subtract elapsed ticks first and multiply before dividing, so an
            // exact pixel boundary is not rounded down by 1 - elapsed/duration.
            double remainingTicks = duration.Ticks - Math.Max(elapsed.Ticks, 0L);
            int x = (int)(-dx * (double)cellWidth * distance * remainingTicks / duration.Ticks);
            int y = (int)(-dy * (double)cellHeight * distance * remainingTicks / duration.Ticks);
            return reversed ? new Point(-x, -y) : new Point(x, y);
        }
    }
}
