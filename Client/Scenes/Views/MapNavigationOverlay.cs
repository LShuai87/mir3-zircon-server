using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.CompilerServices;
using Client.Controls;
using Client.Envir;
using Client.Navigation;
using SlimDX;
using SlimDX.Direct3D9;

namespace Client.Scenes.Views
{
    /// <summary>Shared native-image coordinates and cached, clipped route rendering.</summary>
    internal static class MapNavigationOverlay
    {
        private static readonly ConditionalWeakTable<DXControl, RouteDrawing> Drawings = new ConditionalWeakTable<DXControl, RouteDrawing>();
        private static bool ValidScale(float value) => value > 0 && !float.IsNaN(value) && !float.IsInfinity(value);

        internal static bool TryMapPoint(Point screen, Rectangle image, Rectangle viewport,
            float scaleX, float scaleY, Size mapSize, out Point point)
        {
            point = Point.Empty;
            if (!ValidScale(scaleX) || !ValidScale(scaleY) || mapSize.Width <= 0 || mapSize.Height <= 0 ||
                !image.Contains(screen) || !viewport.Contains(screen)) return false;
            point = new Point((int)((screen.X - image.X) / scaleX), (int)((screen.Y - image.Y) / scaleY));
            return point.X >= 0 && point.Y >= 0 && point.X < mapSize.Width && point.Y < mapSize.Height;
        }

        internal static bool IsClick(Point start, Point end, bool dragged)
            => !dragged && Math.Abs((long)start.X - end.X) <= 4 && Math.Abs((long)start.Y - end.Y) <= 4;

        internal static Rectangle VisibleBounds(DXControl image)
        {
            var clip = image.DisplayArea;
            for (var parent = image.Parent; parent != null; parent = parent.Parent)
                clip = Rectangle.Intersect(clip, parent.DisplayArea);
            return clip;
        }

        // Runs once per navigation change, never once per frame. Eight-way collinear runs retain their endpoints.
        internal static Point[] CompressRoute(IReadOnlyList<Point> route)
        {
            if (route == null || route.Count == 0) return new Point[0];
            var points = new List<Point>(Math.Min(route.Count, 1024));
            points.Add(route[0]);
            for (int i = 1; i < route.Count; i++)
            {
                Point current = route[i];
                if (current == points[points.Count - 1]) continue;
                if (points.Count > 1)
                {
                    Point a = points[points.Count - 2], b = points[points.Count - 1];
                    long ax = (long)b.X - a.X, ay = (long)b.Y - a.Y;
                    long bx = (long)current.X - b.X, by = (long)current.Y - b.Y;
                    if (ax * by == ay * bx && Math.Sign(ax) == Math.Sign(bx) && Math.Sign(ay) == Math.Sign(by))
                    { points[points.Count - 1] = current; continue; }
                }
                points.Add(current);
            }
            return points.ToArray();
        }

        internal sealed class RouteDrawing
        {
            private MapNavigationController navigation;
            private bool dirty = true;
            private Point[] turns = new Point[0];
            private Vector2[] pixels = new Vector2[0];
            private readonly Vector2[] targetDiamond = new Vector2[5];
            private Rectangle lastImage, lastClip;
            private float lastScaleX, lastScaleY;
            internal int RebuildCount { get; private set; }
            internal Vector2[] Pixels => pixels;
            internal void Invalidate() { dirty = true; }
            internal void Bind(MapNavigationController value)
            {
                if (navigation == value) return;
                if (navigation != null) navigation.Changed -= Invalidate;
                navigation = value;
                if (navigation != null) navigation.Changed += Invalidate;
                dirty = true;
            }
            internal void Update(IReadOnlyList<Point> route, Rectangle image, Rectangle clip, float scaleX, float scaleY)
            {
                if (!dirty && image == lastImage && clip == lastClip && scaleX == lastScaleX && scaleY == lastScaleY) return;
                if (dirty) turns = CompressRoute(route);
                lastImage = image; lastClip = clip; lastScaleX = scaleX; lastScaleY = scaleY;
                var result = new List<Vector2>(turns.Length);
                foreach (Point turn in turns)
                {
                    var pixel = Project(turn, image, clip, scaleX, scaleY);
                    pixel = new Vector2((float)Math.Round(pixel.X), (float)Math.Round(pixel.Y));
                    if (result.Count == 0 || result[result.Count - 1] != pixel) result.Add(pixel);
                }
                pixels = result.ToArray();
                dirty = false;
                RebuildCount++;
            }
            internal Vector2[] Target(Point point, Rectangle image, Rectangle clip, float scaleX, float scaleY)
            {
                var p = Project(point, image, clip, scaleX, scaleY);
                targetDiamond[0] = new Vector2(p.X - 4, p.Y); targetDiamond[1] = new Vector2(p.X, p.Y - 4);
                targetDiamond[2] = new Vector2(p.X + 4, p.Y); targetDiamond[3] = new Vector2(p.X, p.Y + 4);
                targetDiamond[4] = targetDiamond[0];
                return targetDiamond;
            }
        }

        internal static void Draw(DXControl image, MapNavigationController navigation, float scaleX, float scaleY, bool currentMap)
        {
            if (!currentMap || navigation == null || !navigation.Active || !ValidScale(scaleX) || !ValidScale(scaleY)) return;
            Rectangle clip = VisibleBounds(image);
            if (clip.Width <= 0 || clip.Height <= 0) return;
            RouteDrawing drawing;
            if (!Drawings.TryGetValue(image, out drawing))
            {
                drawing = new RouteDrawing();
                Drawings.Add(image, drawing);
                var owned = drawing;
                image.Disposing += (o, e) => { owned.Bind(null); Drawings.Remove(image); };
            }
            drawing.Bind(navigation);
            drawing.Update(navigation.Route, image.DisplayArea, clip, scaleX, scaleY);
            Surface oldSurface = DXManager.CurrentSurface;
            float oldWidth = DXManager.Line.Width;
            try
            {
                DXManager.SetSurface(DXManager.ScratchSurface);
                DXManager.Device.Clear(ClearFlags.Target, 0, 0, 0);
                DXManager.Line.Width = 2F;
                if (drawing.Pixels.Length >= 2) DXManager.Line.Draw(drawing.Pixels, Color.Gold);
                if (navigation.TargetLocation.HasValue)
                    DXManager.Line.Draw(drawing.Target(navigation.TargetLocation.Value, image.DisplayArea, clip, scaleX, scaleY), Color.OrangeRed);
            }
            finally { DXManager.SetSurface(oldSurface); DXManager.Line.Width = oldWidth; }
            DXControl.PresentTexture(DXManager.ScratchTexture, image.Parent, clip,
                Color.FromArgb((int)(255 * Math.Max(0, Math.Min(1, image.Opacity))), Color.White), image);
        }

        private static Vector2 Project(Point point, Rectangle image, Rectangle clip, float x, float y)
            => new Vector2(image.X - clip.X + point.X * x, image.Y - clip.Y + point.Y * y);
    }
}
