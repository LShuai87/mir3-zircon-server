// Loads production Client controls and overlay via reflection; no game login, map files or packets.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Windows.Forms;
using Client;
using Client.Controls;
using Client.Envir;
using Client.Models;
using Client.Navigation;
using Client.Scenes;
using Client.Scenes.Views;
using Library;
using Library.Network;
using Library.SystemModels;
using MirDB;
using UserObject = Client.Models.UserObject;

internal static class MapNavigationUiTests
{
    private static int checks;
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static readonly Type Overlay = typeof(BigMapDialog).Assembly.GetType("Client.Scenes.Views.MapNavigationOverlay", true);
    private static void Check(bool value, string reason) { checks++; if (!value) throw new Exception(reason); }
    private static FieldInfo Field(Type type, string name)
    { for (; type != null; type = type.BaseType) { var f = type.GetField(name, Flags); if (f != null) return f; } throw new Exception("Missing field " + name); }
    private static void Set(object target, string name, object value) { Field(target.GetType(), name).SetValue(target, value); }
    private static T Get<T>(object target, string name) { return (T)Field(target.GetType(), name).GetValue(target); }
    private static object Call(object target, string name, params object[] args)
    { return target.GetType().GetMethod(name, Flags).Invoke(target, args); }
    private static void Property(object target, string name, object value) { target.GetType().GetProperty(name, Flags).SetValue(target, value); }
    private static void Raise(DXControl control, string name, Point point)
    { var e = Get<EventHandler<MouseEventArgs>>(control, name); if (e != null) e(control, new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0)); }
    private sealed class Root : DXScene { public Root() : base(new Size(1024, 768)) { } }

    private static bool Convert(Point screen, Rectangle image, Rectangle clip, float x, float y, Size map, out Point point)
    {
        var args = new object[] { screen, image, clip, x, y, map, Point.Empty };
        bool result = (bool)Overlay.GetMethod("TryMapPoint", Flags).Invoke(null, args);
        point = (Point)args[6]; return result;
    }
    private static void CoordinatesAndCache()
    {
        Point point;
        Check(Convert(new Point(110, 90), new Rectangle(10, 10, 200, 160), new Rectangle(50, 30, 160, 140), 2, 2, new Size(100, 80), out point) && point == new Point(50, 40), "Panned map conversion mismatch");
        Check(!Convert(new Point(20, 20), new Rectangle(10, 10, 200, 160), new Rectangle(50, 30, 160, 140), 2, 2, new Size(100, 80), out point), "Outside viewport accepted");
        Check(!Convert(new Point(210, 90), new Rectangle(10, 10, 200, 160), new Rectangle(10, 10, 300, 300), 2, 2, new Size(100, 80), out point), "Exclusive right edge accepted");
        foreach (float scale in new[] { 0F, -1F, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            Check(!Convert(new Point(110, 90), new Rectangle(10, 10, 200, 160), new Rectangle(10, 10, 200, 160), scale, 2, new Size(100, 80), out point), "Invalid scale accepted");
        var click = Overlay.GetMethod("IsClick", Flags);
        Check((bool)click.Invoke(null, new object[] { Point.Empty, new Point(4, 4), false }), "Click threshold rejected");
        Check(!(bool)click.Invoke(null, new object[] { Point.Empty, new Point(5, 0), false }), "Drag accepted as click");
        Check(!(bool)click.Invoke(null, new object[] { Point.Empty, Point.Empty, true }), "Drag returning to origin became click");
        var straight = Enumerable.Range(0, 100000).Select(i => new Point(i, i)).ToArray();
        var turns = (Point[])Overlay.GetMethod("CompressRoute", Flags).Invoke(null, new object[] { straight });
        Check(turns.Length == 2 && turns[0] == straight[0] && turns[1] == straight[straight.Length - 1], "100k straight route not compressed");
        var bend = new[] { new Point(0, 0), new Point(1, 0), new Point(2, 0), new Point(2, 1), new Point(2, 2), new Point(1, 2) };
        turns = (Point[])Overlay.GetMethod("CompressRoute", Flags).Invoke(null, new object[] { bend });
        Check(turns.SequenceEqual(new[] { bend[0], bend[2], bend[4], bend[5] }), "Route bend/reversal lost");
        var drawing = Activator.CreateInstance(Overlay.GetNestedType("RouteDrawing", Flags), true);
        var image = new Rectangle(20, 20, 400, 400); var clip = new Rectangle(30, 30, 200, 200);
        Call(drawing, "Update", straight, image, clip, .5F, .5F);
        object pixels = drawing.GetType().GetProperty("Pixels", Flags).GetValue(drawing);
        for (int frame = 0; frame < 200; frame++)
        {
            Call(drawing, "Update", straight, image, clip, .5F, .5F);
            Check(ReferenceEquals(pixels, drawing.GetType().GetProperty("Pixels", Flags).GetValue(drawing)), "Unchanged frame reallocated path pixels");
        }
        Check((int)drawing.GetType().GetProperty("RebuildCount", Flags).GetValue(drawing) == 1, "Unchanged route rebuilt every frame");
        Call(drawing, "Invalidate"); Call(drawing, "Update", bend, image, clip, .5F, .5F);
        Check((int)drawing.GetType().GetProperty("RebuildCount", Flags).GetValue(drawing) == 2, "Route invalidation missed");
    }

    private static void Controls(Root root, GameScene scene, MapControl map, MapNavigationController nav)
    {
        var entries = Enumerable.Range(1, 50).Select(i => new MapNpcEntry { ObjectId = (uint)i, NpcIndex = -1, Name = "NPC " + i.ToString("D2"), Location = new Point(i, 10) }).ToList();
        Set(nav, "npcs", entries); Property(nav, "DirectoryAvailable", true);
        using (var big = new BigMapDialog { Parent = root })
        using (var mini = new MiniMapDialog { Parent = root })
        {
            scene.BigMapBox = big; scene.MiniMapBox = mini;
            Set(big, "_SelectedInfo", map.MapInfo);
            big.SetClientSize(new Size(600, 400));
            BigMapDialog.ScaleX = BigMapDialog.ScaleY = 2;
            Call(big, "ClearNavigationMarkers");
            Call(big, "RefreshNavigationUi");
            var rows = Get<List<DXButton>>(big, "npcRows");
            var markers = Get<Dictionary<uint, DXControl>>(big, "actualNpcMarkers");
            Check(Get<DXControl>(big, "npcPanel").Size.Width == 224, "NPC panel width changed");
            Check(rows.Count == 50 && markers.Count == 50, "Full directory missing rows or markers: " + rows.Count + "/" + markers.Count + " current=" + nav.MapIndex + "/" + big.SelectedInfo.Index);
            Check(markers[2].Location == new Point(2, 18), "Marker did not use actual NPC coordinate");
            var scroll = Get<DXVScrollBar>(big, "npcScroll"); scroll.Value = 52;
            Check(rows[0].Location.Y == -52, "NPC scroll did not offset rows");
            Property(nav, "Active", true);
            Get<DXTextBox>(big, "npcSearch").TextBox.Text = "NPC 02";
            Check(rows.Count == 1 && (uint)rows[0].Tag == 2 && nav.Active, "Search changed navigation or matched wrong identity");
            Get<DXTextBox>(big, "npcSearch").TextBox.Text = "";
            Check(rows.Count == 50 && nav.Active, "Clearing search changed navigation");
            Property(nav, "Active", false);
            var marker = markers[2]; var origin = new Point(30, 30);
            Raise(marker, "MouseDown", origin); Raise(marker, "MouseMove", new Point(40, 30)); Raise(marker, "MouseClick", new Point(40, 30));
            Check(!Get<uint?>(big, "selectedNpcId").HasValue, "Dragging NPC marker selected it");
            Raise(marker, "MouseDown", origin); Raise(marker, "MouseClick", origin);
            Check(Get<uint?>(big, "selectedNpcId") == 2 && marker.Border, "Marker selection/highlight missing");
            Call(big, "RefreshNavigationUi");
            Check(Get<uint?>(big, "selectedNpcId") == 2 && rows.Single(r => (uint)r.Tag == 2).Label.ForeColour == Color.Gold, "Selection did not survive inactive route");
            MiniMapDialog.ScaleX = MiniMapDialog.ScaleY = 2;
            Call(mini, "RefreshNavigationUi");
            Check(Get<Dictionary<uint, DXControl>>(mini, "navigationNpcMarkers").Count == 50, "Minimap actual NPC markers missing");
            var miniImage = Get<DXImageControl>(mini, "Image");
            Property(nav, "StatusText", "sentinel");
            Raise(miniImage, "MouseDown", origin); Raise(miniImage, "MouseMove", new Point(40, 30)); Raise(miniImage, "MouseClick", new Point(40, 30));
            Check(nav.StatusText == "sentinel", "Minimap drag started navigation");
            using (var parent = new DXControl { Parent = root, Location = new Point(50, 50), Size = new Size(100, 90) })
            using (var image = new DXControl { Parent = parent, Location = new Point(-10, -5), Size = new Size(200, 200) })
                Check((Rectangle)Overlay.GetMethod("VisibleBounds", Flags).Invoke(null, new object[] { image }) == parent.DisplayArea, "Overlay not clipped to parent viewport");
            entries = entries.Where(n => n.ObjectId != 2).ToList(); Set(nav, "npcs", entries); Call(big, "RefreshNavigationUi");
            Check(!Get<uint?>(big, "selectedNpcId").HasValue && rows.Count == 49, "Removed NPC selection retained");
            Set(big, "_SelectedInfo", new MapInfo());
            // Fresh MapInfo has the same default ID, so change its ID through the DB backing field.
            Property(big.SelectedInfo, "Index", 999);
            Call(big, "RefreshNavigationUi");
            Check(rows.Count == 0 && !Get<DXTextBox>(big, "npcSearch").Enabled, "Foreign-map directory remained interactive");
            scene.BigMapBox = null; scene.MiniMapBox = null;
        }
    }
    [STAThread] private static int Main()
    {
        string libraryFile = Path.GetTempFileName();
        try
        {
            CoordinatesAndCache();
            using (var target = new TargetForm { ClientSize = new Size(1024, 768) })
            using (var maps = new MirLibrary(libraryFile) { Loaded = true, Images = new MirImage[0] })
            {
                CEnvir.Target = target; CEnvir.Connection = null; CEnvir.LibraryList[LibraryFile.MiniMap] = maps;
                using (var root = new Root { IsVisible = true })
                {
                    Globals.NPCInfoList = (DBCollection<NPCInfo>)FormatterServices.GetUninitializedObject(typeof(DBCollection<NPCInfo>)); Globals.NPCInfoList.Binding = new List<NPCInfo>();
                    Globals.MovementInfoList = (DBCollection<MovementInfo>)FormatterServices.GetUninitializedObject(typeof(DBCollection<MovementInfo>)); Globals.MovementInfoList.Binding = new List<MovementInfo>();
                    var scene = (GameScene)FormatterServices.GetUninitializedObject(typeof(GameScene)); GC.SuppressFinalize(scene);
                    GameScene.Game = scene; DXControl.ActiveScene = root; Set(scene, "_Size", root.Size);
                    scene.DataDictionary = new SortedDictionary<uint, ClientObjectData>();
                    var user = (UserObject)FormatterServices.GetUninitializedObject(typeof(UserObject)); Set(scene, "_User", user);
                    using (var map = new MapControl { Width = 100, Height = 80 })
                    {
                        scene.MapControl = map; Set(map, "_MapInfo", new MapInfo());
                        using (var nav = new MapNavigationController(scene))
                        { Set(scene, "<Navigation>k__BackingField", nav); Controls(root, scene, map, nav); }
                    }
                }
            }
            Console.WriteLine("Map navigation UI: " + checks + " checks passed; production overlay/cache and real DX list/search/scroll/markers. No game login or packets.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally { CEnvir.Target = null; CEnvir.LibraryList.Remove(LibraryFile.MiniMap); GameScene.Game = null; DXControl.ActiveScene = null; File.Delete(libraryFile); }
    }
}
