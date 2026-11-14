using System;
using System.Collections.Generic;
using System.Drawing;

namespace Client.Navigation
{
    /// <summary>Shared bounded terrain/portal/occupancy rules. Diagonals follow server destination rules.</summary>
    public sealed class NavigationGrid
    {
        public int Width { get; }
        public int Height { get; }
        private readonly Func<Point, bool> terrain;
        private readonly ISet<Point> portals, occupied;
        private readonly Func<Point, bool> constraint;
        public NavigationGrid(int width, int height, Func<Point, bool> terrain,
            ISet<Point> portals, ISet<Point> occupied, Func<Point, bool> constraint = null)
        { Width = width; Height = height; this.terrain = terrain; this.portals = portals; this.occupied = occupied; this.constraint = constraint; }
        public bool InBounds(Point p) => p.X >= 0 && p.Y >= 0 && p.X < Width && p.Y < Height;
        public bool CanEnter(Point p) => InBounds(p) && terrain(p) && (portals == null || !portals.Contains(p)) &&
            (occupied == null || !occupied.Contains(p)) && (constraint == null || constraint(p));
        public static int Distance(Point a, Point b) => Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
    }
}
