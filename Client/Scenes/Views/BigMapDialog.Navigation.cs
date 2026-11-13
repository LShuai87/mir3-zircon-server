using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Client.Controls;
using Client.Envir;
using Library.Network;
using Library.SystemModels;

namespace Client.Scenes.Views
{
    public sealed partial class BigMapDialog
    {
        private const int NpcPanelWidth = 224;
        private const int NpcRowHeight = 30;
        private const int NavigationFooterHeight = 36;
        private DXControl npcPanel, npcList, navigationFooter;
        private DXTextBox npcSearch;
        private DXVScrollBar npcScroll;
        private DXLabel directoryLabel, navigationLabel;
        private DXLabel stopNavigation;
        private readonly List<NpcDirectoryRow> npcRows = new List<NpcDirectoryRow>();
        private readonly Dictionary<uint, DXControl> actualNpcMarkers = new Dictionary<uint, DXControl>();
        private IReadOnlyList<MapNpcEntry> displayedNpcs;
        private Size navigationMapSize, navigationSceneSize;
        private bool layingOutNavigation;
        private Point imagePointerDown;
        private bool imagePointerDragged;
        private uint? selectedNpcId;
        private Point markerPointerDown;
        private bool markerPointerDragged, markerPointerPressed;
        private bool CurrentNavigationMap => SelectedInfo != null && GameScene.Game?.Navigation?.IsCurrentMap(SelectedInfo.Index) == true;

        private void InitializeNavigationUi()
        {
            npcPanel = new DXControl { Parent = this, DrawTexture = true, BackColour = Color.FromArgb(20, 18, 15), Border = true, BorderColour = Color.FromArgb(110, 90, 60) };
            new DXLabel { Parent = npcPanel, Text = "当前地图 NPC", Location = new Point(10, 7), ForeColour = Color.Gold };
            npcSearch = new DXTextBox { Parent = npcPanel, Location = new Point(10, 31), Size = new Size(204, 24), Hint = "输入 NPC 名称搜索" };
            npcSearch.TextBox.TextChanged += (o, e) => { npcScroll.Value = 0; RebuildNpcRows(); };
            directoryLabel = new DXLabel { Parent = npcPanel, AutoSize = false, Location = new Point(10, 61), Size = new Size(204, 24), DrawFormat = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix, ForeColour = Color.Silver };
            new DXControl { Parent = npcPanel, Location = new Point(10, 89), Size = new Size(204, 1), DrawTexture = true, BackColour = Color.FromArgb(69, 57, 38), IsControl = false };
            npcList = new DXControl { Parent = npcPanel, Location = new Point(8, 96) };
            npcScroll = new DXVScrollBar { Parent = npcPanel, Change = NpcRowHeight };
            npcScroll.ValueChanged += (o, e) => PositionNpcRows();
            npcList.MouseWheel += npcScroll.DoMouseWheel;
            npcPanel.MouseWheel += npcScroll.DoMouseWheel;
            navigationFooter = new DXControl { Parent = this, DrawTexture = true, BackColour = Color.FromArgb(14, 12, 10) };
            navigationLabel = new DXLabel { Parent = navigationFooter, AutoSize = false, DrawFormat = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix, ForeColour = Color.Gold, IsControl = false };
            stopNavigation = new DXLabel { Parent = navigationFooter, AutoSize = false, Size = new Size(72, 26), Text = "停止寻路", DrawFormat = TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix, ForeColour = Color.Gold, Border = true, BorderColour = Color.FromArgb(110, 90, 60) };
            stopNavigation.MouseEnter += (o, e) => stopNavigation.ForeColour = Color.White;
            stopNavigation.MouseLeave += (o, e) => stopNavigation.ForeColour = Color.Gold;
            stopNavigation.MouseClick += (o, e) => { if (e.Button == MouseButtons.Left) GameScene.Game.Navigation?.Cancel("已停止寻路"); };
            Image.Movable = true;
            Image.IgnoreMoveBounds = true;
            Image.MouseDown += (o, e) => { imagePointerDown = e.Location; imagePointerDragged = false; };
            Image.MouseMove += (o, e) => { if (Image.IsMoving && !MapNavigationOverlay.IsClick(imagePointerDown, e.Location, false)) imagePointerDragged = true; };
            Image.Moving += (o, e) => ClampNavigationImage();
            Image.BeforeChildrenDraw += (o, e) => MapNavigationOverlay.Draw(Image, GameScene.Game.Navigation, ScaleX, ScaleY, CurrentNavigationMap);
        }

        private void LayoutNavigationUi()
        {
            if (npcPanel == null || layingOutNavigation) return;
            layingOutNavigation = true;
            try
            {
                int mapWidth = Math.Max(1, ClientArea.Width - NpcPanelWidth);
                int mapHeight = Math.Max(1, ClientArea.Height - NavigationFooterHeight);
                Panel.Location = ClientArea.Location;
                Panel.Size = new Size(mapWidth, mapHeight);
                npcPanel.Location = new Point(ClientArea.X + mapWidth, ClientArea.Y);
                npcPanel.Size = new Size(NpcPanelWidth, mapHeight);
                npcList.Size = new Size(194, Math.Max(1, mapHeight - 104));
                npcScroll.Location = new Point(203, 96);
                npcScroll.Size = new Size(14, npcList.Size.Height);
                npcScroll.VisibleSize = npcList.Size.Height;
                navigationFooter.Location = new Point(ClientArea.X, ClientArea.Y + mapHeight);
                navigationFooter.Size = new Size(ClientArea.Width, NavigationFooterHeight);
                navigationLabel.Location = new Point(10, 0);
                navigationLabel.Size = new Size(Math.Max(1, ClientArea.Width - 100), NavigationFooterHeight);
                stopNavigation.Location = new Point(ClientArea.Width - stopNavigation.Size.Width - 8, (NavigationFooterHeight - stopNavigation.Size.Height) / 2);
                ClampNavigationImage();
                PositionNpcRows();
            }
            finally { layingOutNavigation = false; }
        }

        private void FitNavigationWindow()
        {
            navigationSceneSize = GameScene.Game.Size;
            int width = Math.Max(1, Image.Size.Width), height = Math.Max(280, Image.Size.Height);
            // Preserve the original bitmap scale. Large maps use a clipped, draggable viewport.
            SetClientSize(new Size(width + NpcPanelWidth, height + NavigationFooterHeight));
            int overheadX = Size.Width - ClientArea.Width, overheadY = Size.Height - ClientArea.Height;
            SetClientSize(new Size(Math.Min(width + NpcPanelWidth, Math.Max(320, navigationSceneSize.Width - overheadX - 16)),
                Math.Min(height + NavigationFooterHeight, Math.Max(240, navigationSceneSize.Height - overheadY - 16))));
            Location = new Point(Math.Max(0, (navigationSceneSize.Width - Size.Width) / 2), Math.Max(0, (navigationSceneSize.Height - Size.Height) / 2));
            LayoutNavigationUi();
        }

        private void ClampNavigationImage()
        {
            if (Image == null || Panel == null) return;
            Image.Location = new Point(Math.Max(Math.Min(0, Panel.Size.Width - Image.Size.Width), Math.Min(0, Image.Location.X)),
                Math.Max(Math.Min(0, Panel.Size.Height - Image.Size.Height), Math.Min(0, Image.Location.Y)));
        }

        private void RefreshNavigationUi()
        {
            var nav = GameScene.Game?.Navigation;
            if (nav == null || npcPanel == null) return;
            bool current = CurrentNavigationMap;
            navigationLabel.Text = current ? nav.StatusText : "请返回当前地图后寻路";
            stopNavigation.Enabled = nav.Active;
            npcSearch.Enabled = current;
            directoryLabel.Text = current ? nav.DirectoryStatus : "浏览其他地图；NPC 名单仅适用于当前地图";
            var source = current && nav.DirectoryAvailable ? nav.Npcs : null;
            if (!ReferenceEquals(displayedNpcs, source))
            {
                displayedNpcs = source;
                if (selectedNpcId.HasValue && (source == null || !source.Any(n => n.ObjectId == selectedNpcId.Value))) selectedNpcId = null;
                RebuildNpcRows();
                RefreshActualNpcMarkers();
            }
            RefreshNpcSelection();
        }

        private void RebuildNpcRows()
        {
            foreach (var row in npcRows) row.Dispose();
            npcRows.Clear();
            string filter = npcSearch.TextBox.Text.Trim();
            if (displayedNpcs != null)
                foreach (var entry in displayedNpcs.Where(n => (n.Name ?? string.Empty).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderBy(n => n.Name).ThenBy(n => n.ObjectId))
                {
                    var captured = entry;
                    var row = new NpcDirectoryRow(entry) { Parent = npcList, Tag = entry.ObjectId };
                    row.MouseClick += (o, e) => { if (e.Button == MouseButtons.Left && CurrentNavigationMap) SelectNpc(captured); };
                    row.MouseWheel += npcScroll.DoMouseWheel;
                    npcRows.Add(row);
                }
            PositionNpcRows();
        }

        private void PositionNpcRows()
        {
            if (npcScroll == null || npcList == null) return;
            npcScroll.MaxValue = Math.Max(npcList.Size.Height, npcRows.Count * NpcRowHeight);
            for (int i = 0; i < npcRows.Count; i++) npcRows[i].Location = new Point(0, i * NpcRowHeight - npcScroll.Value);
        }

        // Text and separators share one row hit area, independent of button sprite dimensions.
        private sealed class NpcDirectoryRow : DXControl
        {
            public DXLabel NameLabel { get; }
            public DXLabel CoordinatesLabel { get; }
            private bool selected, hovered;

            public NpcDirectoryRow(MapNpcEntry entry)
            {
                Size = new Size(194, NpcRowHeight);
                Hint = $"{entry.Name} ({entry.Location.X}, {entry.Location.Y})";
                NameLabel = new DXLabel { Parent = this, IsControl = false, AutoSize = false,
                    Location = new Point(4, 0), Size = new Size(118, NpcRowHeight - 1), Text = entry.Name,
                    DrawFormat = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix };
                CoordinatesLabel = new DXLabel { Parent = this, IsControl = false, AutoSize = false,
                    Location = new Point(122, 0), Size = new Size(68, NpcRowHeight - 1), Text = $"({entry.Location.X},{entry.Location.Y})",
                    DrawFormat = TextFormatFlags.SingleLine | TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix };
                new DXControl { Parent = this, IsControl = false, DrawTexture = true, BackColour = Color.FromArgb(57, 48, 34),
                    Location = new Point(4, NpcRowHeight - 1), Size = new Size(186, 1) };
                MouseEnter += (o, e) => { hovered = true; UpdateColours(); };
                MouseLeave += (o, e) => { hovered = false; UpdateColours(); };
                UpdateColours();
            }

            public void SetSelected(bool value)
            {
                if (selected == value) return;
                selected = value;
                UpdateColours();
            }

            private void UpdateColours()
            {
                NameLabel.ForeColour = selected ? Color.Gold : hovered ? Color.White : Color.Gainsboro;
                CoordinatesLabel.ForeColour = selected ? Color.Gold : Color.FromArgb(166, 155, 134);
                BackColour = selected ? Color.FromArgb(42, 34, 20) : Color.FromArgb(30, 26, 20);
                DrawTexture = selected || hovered;
            }
        }

        private void RefreshActualNpcMarkers()
        {
            foreach (var marker in actualNpcMarkers.Values) marker.Dispose();
            actualNpcMarkers.Clear();
            if (!CurrentNavigationMap || displayedNpcs == null || ScaleX <= 0 || ScaleY <= 0) return;
            foreach (var entry in displayedNpcs)
            {
                var info = Library.Globals.NPCInfoList.Binding.FirstOrDefault(n => n.Index == entry.NpcIndex);
                DXControl marker = info == null ? new DXControl { DrawTexture = true, BackColour = Color.LimeGreen, Size = new Size(5, 5) } : GameScene.Game.GetNPCControl(info);
                marker.Parent = Image;
                marker.Opacity = Opacity;
                marker.Hint = $"{entry.Name} ({entry.Location.X}, {entry.Location.Y})";
                marker.Location = new Point((int)(entry.Location.X * ScaleX) - marker.Size.Width / 2, (int)(entry.Location.Y * ScaleY) - marker.Size.Height / 2);
                var captured = entry;
                marker.MouseDown += (o, e) => { markerPointerDown = e.Location; markerPointerDragged = false; markerPointerPressed = e.Button == MouseButtons.Left; };
                marker.MouseMove += (o, e) => { if (markerPointerPressed && !MapNavigationOverlay.IsClick(markerPointerDown, e.Location, false)) markerPointerDragged = true; };
                marker.MouseClick += (o, e) =>
                {
                    bool click = markerPointerPressed && e.Button == MouseButtons.Left && MapNavigationOverlay.IsClick(markerPointerDown, e.Location, markerPointerDragged);
                    markerPointerPressed = false;
                    if (click && CurrentNavigationMap) SelectNpc(captured);
                };
                actualNpcMarkers[entry.ObjectId] = marker;
            }
        }

        private void SelectNpc(MapNpcEntry entry)
        {
            selectedNpcId = entry.ObjectId;
            RefreshNpcSelection();
            GameScene.Game.Navigation.NavigateToNpc(entry);
        }

        private void RefreshNpcSelection()
        {
            foreach (var row in npcRows)
            {
                bool selected = selectedNpcId.HasValue && row.Tag is uint && (uint)row.Tag == selectedNpcId.Value;
                row.SetSelected(selected);
            }
            foreach (var pair in actualNpcMarkers)
            {
                pair.Value.Border = selectedNpcId == pair.Key;
                pair.Value.BorderSize = 2;
                pair.Value.BorderColour = Color.Gold;
                // The border remains visible around both a quest icon and a plain NPC marker.
            }
        }

        public override void Process()
        {
            base.Process();
            if (!IsVisible) return;
            if (navigationSceneSize != GameScene.Game.Size) FitNavigationWindow();
            RefreshNavigationUi();
        }

        private void ClearNavigationMarkers()
        {
            foreach (var marker in actualNpcMarkers.Values) marker.Dispose();
            actualNpcMarkers.Clear();
            displayedNpcs = null;
            selectedNpcId = null;
        }
    }
}
