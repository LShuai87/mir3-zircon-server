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
        private DXControl npcPanel, npcList;
        private DXTextBox npcSearch;
        private DXVScrollBar npcScroll;
        private DXLabel directoryLabel, navigationLabel;
        private DXButton stopNavigation;
        private readonly List<DXButton> npcRows = new List<DXButton>();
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
            npcSearch = new DXTextBox { Parent = npcPanel, Location = new Point(10, 31), Size = new Size(204, 22), Hint = "输入 NPC 名称搜索" };
            npcSearch.TextBox.TextChanged += (o, e) => { npcScroll.Value = 0; RebuildNpcRows(); };
            directoryLabel = new DXLabel { Parent = npcPanel, AutoSize = false, Location = new Point(10, 59), Size = new Size(204, 38), DrawFormat = TextFormatFlags.WordBreak, ForeColour = Color.Silver };
            npcList = new DXControl { Parent = npcPanel, Location = new Point(8, 100) };
            npcScroll = new DXVScrollBar { Parent = npcPanel, Change = 26 };
            npcScroll.ValueChanged += (o, e) => PositionNpcRows();
            npcList.MouseWheel += npcScroll.DoMouseWheel;
            npcPanel.MouseWheel += npcScroll.DoMouseWheel;
            navigationLabel = new DXLabel { Parent = this, AutoSize = false, DrawFormat = TextFormatFlags.WordBreak, ForeColour = Color.Gold };
            stopNavigation = new DXButton { Parent = this, Size = new Size(66, 24), ButtonType = ButtonType.SmallButton, Label = { Text = "停止" } };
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
                int mapHeight = Math.Max(1, ClientArea.Height - 40);
                Panel.Location = ClientArea.Location;
                Panel.Size = new Size(mapWidth, mapHeight);
                npcPanel.Location = new Point(ClientArea.X + mapWidth, ClientArea.Y);
                npcPanel.Size = new Size(NpcPanelWidth, mapHeight);
                npcList.Size = new Size(190, Math.Max(1, mapHeight - 108));
                npcScroll.Location = new Point(201, 100);
                npcScroll.Size = new Size(14, npcList.Size.Height);
                npcScroll.VisibleSize = npcList.Size.Height;
                navigationLabel.Location = new Point(ClientArea.X + 7, ClientArea.Y + mapHeight + 5);
                navigationLabel.Size = new Size(Math.Max(1, ClientArea.Width - 86), 33);
                stopNavigation.Location = new Point(ClientArea.Right - 73, ClientArea.Y + mapHeight + 6);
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
            SetClientSize(new Size(width + NpcPanelWidth, height + 40));
            int overheadX = Size.Width - ClientArea.Width, overheadY = Size.Height - ClientArea.Height;
            SetClientSize(new Size(Math.Min(width + NpcPanelWidth, Math.Max(320, navigationSceneSize.Width - overheadX - 16)),
                Math.Min(height + 40, Math.Max(240, navigationSceneSize.Height - overheadY - 16))));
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
                    var row = new DXButton { Parent = npcList, Size = new Size(188, 25), ButtonType = ButtonType.SmallButton,
                        Tag = entry.ObjectId, Hint = $"{entry.Name} ({entry.Location.X}, {entry.Location.Y})", Label = { Text = $"{entry.Name}  ({entry.Location.X},{entry.Location.Y})" } };
                    row.MouseClick += (o, e) => { if (e.Button == MouseButtons.Left && CurrentNavigationMap) SelectNpc(captured); };
                    row.MouseWheel += npcScroll.DoMouseWheel;
                    npcRows.Add(row);
                }
            PositionNpcRows();
        }

        private void PositionNpcRows()
        {
            if (npcScroll == null || npcList == null) return;
            npcScroll.MaxValue = Math.Max(npcList.Size.Height, npcRows.Count * 26);
            for (int i = 0; i < npcRows.Count; i++) npcRows[i].Location = new Point(0, i * 26 - npcScroll.Value);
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
                row.Label.ForeColour = selected ? Color.Gold : Color.White;
                row.Border = selected;
                row.BorderColour = Color.Gold;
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
