using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Client.Controls;
using Library.Network;
using Library.SystemModels;

namespace Client.Scenes.Views
{
    public sealed partial class MiniMapDialog
    {
        private readonly Dictionary<uint, DXControl> navigationNpcMarkers = new Dictionary<uint, DXControl>();
        private IReadOnlyList<MapNpcEntry> navigationNpcs;
        private Point navigationPointerDown;
        private bool navigationDragged;
        private bool navigationPointerPressed;

        private void InitializeNavigationUi()
        {
            Image.BeforeChildrenDraw += (o, e) => MapNavigationOverlay.Draw(Image, GameScene.Game.Navigation, ScaleX, ScaleY,
                mapSource.MapInfo != null && GameScene.Game.Navigation?.IsCurrentMap(mapSource.MapInfo.Index) == true);
            Image.MouseDown += NavigationPointerDown;
            Image.MouseMove += NavigationPointerMove;
            Image.MouseClick += (o, e) =>
            {
                bool click = FinishNavigationClick(e);
                var nav = GameScene.Game?.Navigation;
                if (!click || nav == null || mapSource.MapInfo == null || !nav.IsCurrentMap(mapSource.MapInfo.Index)) return;
                Point point;
                if (MapNavigationOverlay.TryMapPoint(e.Location, Image.DisplayArea, MapNavigationOverlay.VisibleBounds(Image),
                    ScaleX, ScaleY, new Size(mapSource.Width, mapSource.Height), out point)) nav.NavigateTo(point);
            };
            // A marker owns its mouse input; the image remains the only draggable map surface.
        }

        private void NavigationPointerDown(object sender, MouseEventArgs e)
        {
            navigationPointerPressed = e.Button == MouseButtons.Left;
            navigationPointerDown = e.Location;
            navigationDragged = false;
        }

        private void NavigationPointerMove(object sender, MouseEventArgs e)
        {
            if (navigationPointerPressed && !MapNavigationOverlay.IsClick(navigationPointerDown, e.Location, false)) navigationDragged = true;
        }

        private bool FinishNavigationClick(MouseEventArgs e)
        {
            bool click = e != null && e.Button == MouseButtons.Left && navigationPointerPressed &&
                MapNavigationOverlay.IsClick(navigationPointerDown, e.Location, navigationDragged);
            navigationPointerPressed = false;
            return click;
        }

        private void RefreshNavigationUi()
        {
            var nav = GameScene.Game?.Navigation;
            var entries = nav != null && nav.DirectoryAvailable && mapSource.MapInfo != null && nav.IsCurrentMap(mapSource.MapInfo.Index) ? nav.Npcs : null;
            if (ReferenceEquals(entries, navigationNpcs)) return;
            navigationNpcs = entries;
            RefreshNavigationNpcMarkers();
        }

        private void RefreshNavigationNpcMarkers()
        {
            foreach (var marker in navigationNpcMarkers.Values) marker.Dispose();
            navigationNpcMarkers.Clear();
            if (navigationNpcs == null || ScaleX <= 0 || ScaleY <= 0) return;
            foreach (var entry in navigationNpcs)
            {
                var info = Library.Globals.NPCInfoList.Binding.FirstOrDefault(n => n.Index == entry.NpcIndex);
                DXControl marker = info == null ? new DXControl { DrawTexture = true, BackColour = Color.LimeGreen, Size = new Size(5, 5) } : GameScene.Game.GetNPCControl(info);
                marker.Parent = Image;
                marker.Opacity = Opacity;
                marker.Hint = $"{entry.Name} ({entry.Location.X}, {entry.Location.Y})";
                marker.Location = new Point((int)(entry.Location.X * ScaleX) - marker.Size.Width / 2, (int)(entry.Location.Y * ScaleY) - marker.Size.Height / 2);
                marker.MouseDown += NavigationPointerDown;
                marker.MouseMove += NavigationPointerMove;
                var captured = entry;
                marker.MouseClick += (o, e) =>
                {
                    if (FinishNavigationClick(e) && mapSource.MapInfo != null && GameScene.Game.Navigation?.IsCurrentMap(mapSource.MapInfo.Index) == true)
                        GameScene.Game.Navigation.NavigateToNpc(captured);
                };
                navigationNpcMarkers[entry.ObjectId] = marker;
            }
        }

        private void ClearNavigationMarkers()
        {
            foreach (var marker in navigationNpcMarkers.Values) marker.Dispose();
            navigationNpcMarkers.Clear();
            navigationNpcs = null;
            navigationPointerPressed = false;
        }
    }
}
