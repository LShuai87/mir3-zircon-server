using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Runtime.Serialization;
using System.Windows.Forms;
using Client.Controls;
using Client.Envir;
using Client.Models;
using Client.Scenes;
using Client.Scenes.Views;
using Library;
using Library.Network;
using C = Library.Network.ClientPackets;
using S = Library.Network.ServerPackets;

internal static partial class OfficialUiMiniMapLayoutTests
{
    private static void RenderAttackSelector(TestScene root, GameScene scene, MiniMapDialog d, SlimDX.Direct3D9.Device device, string output)
    {
        d.SetGameUiMiniMapEnlarged(false); d.SetGameUiMiniMapCollapsed(false);
        d.Location = new Point(858, 0);
        var selector = d.AttackModeSelector;
        var toggle = Get<DXButton>(selector, "toggle");
        selector.RefreshMode();
        string closed = System.IO.Path.Combine(output, "attack-selector-closed.png");
        Capture(d, device, closed, true);
        ClickToolbar(root, toggle);
        string opened = System.IO.Path.Combine(output, "attack-selector-open.png");
        Capture(d, device, opened, true);
        var row = Get<DXButton[]>(selector, "options")[1];
        root.OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, row.DisplayArea.X + 30, row.DisplayArea.Y + 8, 0));
        Capture(d, device, System.IO.Path.Combine(output, "attack-selector-hover.png"), true);
        foreach (string file in new[] { closed, opened })
        using (var bitmap = new Bitmap(file))
        using (var crop = bitmap.Clone(new Rectangle(786, 0, 238, 210), System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            crop.Save(file.Replace(".png", "-crop.png"), System.Drawing.Imaging.ImageFormat.Png);
        selector.Close(); d.Location = new Point(20, 20);
    }

    private static void AttackSelector(TestScene root, GameScene scene, UserObject user)
    {
        var previousConnection = CEnvir.Connection;
        var previousMode = user.AttackMode;
        var previousPanel = scene.MainPanel;
        var panel = (MainPanel)FormatterServices.GetUninitializedObject(typeof(MainPanel));
        GC.SuppressFinalize(panel);
        panel.AttackModeLabel = new DXLabel();
        scene.MainPanel = panel;
        bool previousEnabled = scene.IsEnabled;
        bool previousLogChat = Config.LogChat;
        var connection = (CConnection)FormatterServices.GetUninitializedObject(typeof(CConnection));
        GC.SuppressFinalize(connection);
        connection.Connected = true;
        connection.SendList = new ConcurrentQueue<Packet>();
        CEnvir.Connection = connection;
        Set(scene, "_IsEnabled", true);
        Config.LogChat = false;
        try
        {
            using (var d = new MiniMapDialog { Parent = root, Location = new Point(858, 0), Visible = true })
            {
                scene.MiniMapBox = d;
                var selector = d.AttackModeSelector;
                var toggle = Get<DXButton>(selector, "toggle");
                var options = Get<DXButton[]>(selector, "options");
                Check(selector.Parent == root && selector.Visible && selector.Location == new Point(796, 3), "Selector is not left of legacy minimap header");
                d.UseGameUiMiniMap(GameUiMiniMapLayout.OfficialV1);
                Check(selector.Location == new Point(796, 2), "Official selector does not align with safety/header");
                foreach (var size in new[] { new Size(800, 600), new Size(1024, 768), new Size(1280, 720), new Size(1280, 800), new Size(1366, 768), new Size(1920, 1080) })
                {
                    root.Size = size; d.Location = new Point(size.Width - d.Size.Width, 0);
                    Check(selector.DisplayArea.Right < d.DisplayArea.Left && selector.DisplayArea.Top == d.DisplayArea.Top + 2, "Selector overlaps minimap at " + size);
                }
                root.Size = new Size(1024, 768); d.Location = new Point(858, 0);
                user.AttackMode = AttackMode.All;
                for (int i = 0; i < options.Length; i++)
                {
                    ClickToolbar(root, toggle, MouseButtons.Right); Check(!selector.Showing, "Right click opened attack menu");
                    ClickToolbar(root, toggle); Check(selector.Showing, "Left click did not open menu");
                    Check(toggle.Label.Text.Length > 0 && toggle.Label.Size == toggle.Size, "Mode caption has no drawable bounds");
                    ClickToolbar(root, options[i]);
                    Packet packet;
                    Check(!selector.Showing && user.AttackMode == (AttackMode)i && toggle.Label.Text == options[i].Label.Text, "Menu selection failed to update shared mode and caption");
                    Check(connection.SendList.TryDequeue(out packet) && packet is C.ChangeAttackMode && ((C.ChangeAttackMode)packet).Mode == (AttackMode)i && connection.SendList.IsEmpty, "Selection queued wrong or duplicate mode packet");
                    ClickToolbar(root, toggle); ClickToolbar(root, options[i]);
                    Check(!selector.Showing && connection.SendList.IsEmpty, "Reselecting current mode queued another packet");
                }
                // Exercise the actual server reply handler and shared keyboard action.
                scene.ChangeAttackMode(AttackMode.Group);
                Check(connection.SendList.TryDequeue(out var next) && ((C.ChangeAttackMode)next).Mode == AttackMode.Group, "Shared shortcut action did not enqueue mode");
                connection.Process(new S.ChangeAttackMode { Mode = AttackMode.Guild });
                Check(toggle.Label.Text == options[(int)AttackMode.Guild].Label.Text && connection.SendList.IsEmpty, "Server reply did not synchronize selector or queued a new request");
                scene.Observer = true; selector.RefreshMode();
                var disabledClick = new MouseEventArgs(MouseButtons.Left, 1, toggle.DisplayArea.X + 20, toggle.DisplayArea.Y + 8, 0);
                root.OnMouseMove(disabledClick); DXControl.MouseControl.OnMouseClick(disabledClick);
                scene.ChangeAttackMode(AttackMode.All);
                Check(!selector.Enabled && !selector.Showing && user.AttackMode == AttackMode.Guild && connection.SendList.IsEmpty, "Observer changed attack mode");
                scene.Observer = false; selector.RefreshMode();
                ClickToolbar(root, toggle); ClickToolbar(root, toggle); Check(!selector.Showing, "Second toggle click did not close menu");
                ClickToolbar(root, toggle);
                var escape = new KeyEventArgs(Keys.Escape); scene.OnKeyDown(escape);
                Check(escape.Handled && !selector.Showing, "Escape did not consume/close popup");
                ClickToolbar(root, toggle);
                var outside = new MouseEventArgs(MouseButtons.Left, 1, 400, 300, 0); root.OnMouseMove(outside); scene.OnMouseDown(outside);
                Check(!selector.Showing, "Outside scene click did not close popup");
                ClickToolbar(root, toggle); d.SetGameUiMiniMapCollapsed(true);
                Check(!selector.Showing && selector.IsVisible, "Collapse hid mode selector or left popup open");
                d.SetGameUiMiniMapEnlarged(true);
                Check(selector.DisplayArea.Right < d.DisplayArea.Left, "Zoom covered mode selector");
                d.Visible = false; Check(!selector.IsVisible && !selector.Showing, "Hidden minimap leaked selector"); d.Visible = true;
                d.Location = new Point(0, root.Size.Height - d.Size.Height);
                ClickToolbar(root, toggle);
                Check(selector.DisplayArea.Left >= 0 && selector.DisplayArea.Bottom <= root.Size.Height, "Menu escaped screen at left/bottom edge");
                d.Dispose(); Check(selector.IsDisposed && !Children(root).Contains(selector), "Minimap disposal leaked sibling selector");
            }
        }
        finally
        {
            scene.Observer = false; Set(scene, "_IsEnabled", previousEnabled); scene.MiniMapBox = null;
            panel.AttackModeLabel.Dispose(); scene.MainPanel = previousPanel;
            CEnvir.Connection = previousConnection; Config.LogChat = previousLogChat;
            Set(user, "_AttackMode", previousMode); root.Size = new Size(1024, 768);
        }
    }
}
