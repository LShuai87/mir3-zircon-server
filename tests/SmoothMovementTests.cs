using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using Client.Envir;
using Client.Models;
using Client.Scenes;
using Client.Scenes.Views;
using Library;
using Library.SystemModels;

internal static class SmoothMovementTests
{
    private static readonly DateTime Start = new DateTime(2026, 1, 1);
    private static int _checks;

    private sealed class FixtureObject : MapObject
    {
        internal MirAnimation MoveAnimation = MirAnimation.Walking;
        internal Frame MoveFrame = new Frame(10, 6, 10, TimeSpan.FromMilliseconds(100));
        internal bool Hit;
        public override ObjectType Race => ObjectType.NPC;
        public override bool MouseOver(Point point) => Hit;
        public override void FrameIndexChanged() { }
        public override void DrawFrameChanged() { }
        public override void MovingOffSetChanged() { }
        public override void SetAnimation(ObjectAction action)
        {
            CurrentAnimation = action.Action == MirAction.Moving ? MoveAnimation : MirAnimation.Standing;
            CurrentFrame = MoveFrame;
        }
        public override void SetAction(ObjectAction action)
        {
            SetFrame(action);
            Direction = action.Direction;
            CurrentLocation = action.Location;
            MoveDistance = action.Action == MirAction.Moving ? (int)action.Extra[0] : action.Action == MirAction.Pushed ? 1 : 0;
        }
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        _checks++;
    }

    private static ObjectAction Move(int x, MagicType magic = MagicType.None)
        => new ObjectAction(MirAction.Moving, MirDirection.Right, new Point(x, 0), 2, magic);

    private static FixtureObject StartMove(MirAnimation animation = MirAnimation.Walking, MagicType magic = MagicType.None)
    {
        CEnvir.Now = Start;
        var obj = new FixtureObject { Frames = new Dictionary<MirAnimation, Frame>(), MoveAnimation = animation };
        obj.SetAction(Move(2, magic));
        return obj;
    }

    private static void Update(MapObject obj, int ms, bool animationTick)
    {
        CEnvir.Now = Start.AddMilliseconds(ms);
        GameScene.Game.MoveFrame = animationTick;
        obj.UpdateFrame();
    }

    private static void ExpectOffset(int x, MapObject obj, string label)
        => Check(obj.MovingOffSet == new Point(x, 0), label + ": " + obj.MovingOffSet);

    private static T Empty<T>() => (T)FormatterServices.GetUninitializedObject(typeof(T));

    public static int Main(string[] args)
    {
        try { Run(args); return 0; }
        catch (Exception ex) { for (var error = ex; error != null; error = error.InnerException) Console.Error.WriteLine(error.GetType().Name + ": " + error.Message); return 1; }
    }

    private static void Run(string[] args)
    {
        GameScene.Game = Empty<GameScene>();
        GC.SuppressFinalize(GameScene.Game);
        StartupConfig();
        if (args.Length > 0)
        {
            if (args[0] == "hot-switch") HotSwitch();
            else if (args[0] == "item-hit") ItemHit();
            else if (args[0] == "occlusion") ForegroundOcclusion();
            else if (args[0] == "run-cadence") RunCadence();
            else if (args[0] == "npc-shadow") NpcShadowSelection();
            else if (args[0] == "east-shelter-shadow") EastShelterShadowSelection();
            else throw new ArgumentException("Unknown case: " + args[0]);
            Console.WriteLine("SmoothMovement {0}: PASS ({1} checks).", args[0], _checks);
            return;
        }
        HotSwitch();
        ItemHit();
        ForegroundOcclusion();
        RunCadence();
        TraceHotSwitch();
        SceneryShadowSelection();
        GlobalMapShadowSelection();
        PanyaVillageShadowSelection();
        EastShelterShadowSelection();
        NpcShadowSelection();
        Config.SmoothMovement = false;
        var obj = StartMove();
        Update(obj, 0, true);
        ExpectOffset(-80, obj, "legacy first frame");
        int initialFrame = obj.DrawFrame;
        Update(obj, 70, false);
        ExpectOffset(-80, obj, "legacy holds between ticks");

        Config.SmoothMovement = true;
        Update(obj, 70, false);
        ExpectOffset(-84, obj, "ordinary moving updates between ticks");
        Check(obj.DrawFrame == initialFrame && obj.FrameIndex == 0, "smooth offset does not advance sprites");
        Config.SmoothMovement = false;
        Update(obj, 80, false);
        ExpectOffset(-80, obj, "live switch immediately falls back without advancing sprites");
        Check(obj.DrawFrame == initialFrame, "switching off does not advance sprites");

        Config.SmoothMovement = true;
        obj = StartMove();
        Update(obj, 0, true);
        ExpectOffset(-96, obj, "new segment starts at the previous grid cell");
        obj.ActionQueue.Add(Move(4));
        Update(obj, 600, false);
        ExpectOffset(0, obj, "segment clamps at end before next movement tick");
        Check(obj.ActionQueue.Count == 1 && obj.CurrentLocation.X == 2 && obj.FrameIndex == 0, "off-tick never consumes an action");
        Update(obj, 600, true);
        Check(obj.ActionQueue.Count == 0 && obj.CurrentLocation.X == 4 && obj.FrameStart == CEnvir.Now, "next action still starts on the tick");
        ExpectOffset(-96, obj, "chained segment uses the new FrameStart in the same update");

        obj = StartMove();
        obj.MoveFrame.Delays[0] = TimeSpan.FromMilliseconds(200);
        obj.SetAction(Move(2));
        Update(obj, 350, false);
        ExpectOffset(-48, obj, "duration uses the sum of the selected frame delays");

        obj = StartMove();
        obj.ActionQueue.AddRange(new[] { Move(4), Move(6) });
        Update(obj, 125, true);
        ExpectOffset(-56, obj, "remote queue speedup applies to interpolated offset");
        Check(obj.FrameIndex == 2, "remote queue speedup also applies to animation");
        obj.MoveFrame.StaticSpeed = true;
        Update(obj, 125, true);
        ExpectOffset(-76, obj, "static speed opts out of offset speedup");
        Check(obj.FrameIndex == 1, "static speed opts out of sprite speedup");
        obj.MoveFrame.Reversed = true;
        Update(obj, 125, true);
        ExpectOffset(76, obj, "reversed frame flips offset");
        Check(obj.FrameIndex == 4, "reversed sprite remains on the legacy index");

        foreach (MirAnimation animation in new[] { MirAnimation.HorseWalking, MirAnimation.HorseRunning, MirAnimation.CreepWalkSlow, MirAnimation.CreepWalkFast })
        {
            obj = StartMove(animation);
            Update(obj, 0, true);
            Update(obj, 70, false);
            ExpectOffset(-80, obj, "special moving animation stays stepped: " + animation);
        }
        obj = StartMove(MirAnimation.Walking, MagicType.Assault);
        Update(obj, 0, true);
        Update(obj, 70, false);
        ExpectOffset(-80, obj, "skill movement stays stepped even if the sprite uses Walking");

        obj = StartMove();
        Update(obj, 130, false);
        obj.ActionQueue.Add(new ObjectAction(MirAction.Pushed, MirDirection.Right, new Point(3, 0)));
        Update(obj, 600, true);
        ExpectOffset(-40, obj, "push starts with the stepped, one-cell offset after smooth moving");
        Update(obj, 645, false);
        ExpectOffset(-40, obj, "pushed offset stays stepped between sprite ticks");

        obj = StartMove();
        Update(obj, 130, false);
        obj.SetAction(new ObjectAction(MirAction.Standing, MirDirection.Left, Point.Empty));
        Update(obj, 130, false);
        ExpectOffset(0, obj, "coordinate correction switches to standing and clears smooth offset");

        obj = StartMove();
        Update(obj, 130, false);
        typeof(MapObject).GetMethod("CancelSmoothMovement", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(obj, null);
        Update(obj, 150, false);
        ExpectOffset(0, obj, "map change retires the old visual segment");
        Check(obj.FrameStart == Start && obj.CurrentAction == MirAction.Moving && obj.CurrentLocation.X == 2, "map change only resets display state");

        var map = Empty<MapControl>();
        GC.SuppressFinalize(map);
        map.FLayer = Empty<MapControl.Floor>();
        GC.SuppressFinalize(map.FLayer);
        GameScene.Game.MapControl = map;
        var user = Empty<UserObject>();
        typeof(GameScene).GetField("_User", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(GameScene.Game, user);
        user.VisibleBuffs = new List<BuffType>();
        user.Frames = new Dictionary<MirAnimation, Frame> { [MirAnimation.Running] = obj.MoveFrame };
        user.ActionQueue = new List<ObjectAction> { Move(4), Move(6) };
        CEnvir.Now = Start;
        user.SetFrame(Move(2));
        user.Direction = MirDirection.Right;
        user.MoveDistance = 2;
        map.FLayer.TextureValid = true;
        Update(user, 125, false);
        ExpectOffset(-76, user, "local user does not get queue speedup");
        Check(!map.FLayer.TextureValid, "a smooth camera offset invalidates the ground cache");
        GameScene.Game.Observer = true;
        int frameBeforeObserverUpdate = user.FrameIndex;
        Update(user, 125, false);
        ExpectOffset(-56, user, "observed user follows remote speedup");
        Check(user.FrameIndex == frameBeforeObserverUpdate && user.ActionQueue.Count == 2, "off-tick observed user only updates offset");
        CameraProjection(map, user);
        Console.WriteLine("SmoothMovement: PASS ({0} checks).", _checks);
    }

    private static void StartupConfig()
    {
        Check(Config.SmoothMovement, "SmoothMovement defaults to on");
        Check(Config.GlobalMapShadowTrial, "global map shadow detection defaults to on");
        const string path = "SmoothMovementTest.ini";
        var readConfig = typeof(ConfigReader).GetMethod("ReadConfig", BindingFlags.Static | BindingFlags.NonPublic);
        File.WriteAllText(path, "[Graphics]\n");
        readConfig.Invoke(null, new object[] { typeof(Config), path, null });
        Check(Config.SmoothMovement, "missing SmoothMovement key keeps the enabled default");
        Check(Config.GlobalMapShadowTrial, "missing GlobalMapShadowTrial key keeps the enabled default");
        File.AppendAllText(path, "SmoothMovement=False\nGlobalMapShadowTrial=False\n");
        readConfig.Invoke(null, new object[] { typeof(Config), path, null });
        Check(!Config.SmoothMovement, "explicit SmoothMovement=False still disables interpolation");
        Check(!Config.GlobalMapShadowTrial, "explicit GlobalMapShadowTrial=False still disables global detection");
        Config.GlobalMapShadowTrial = true;
        Config.SmoothMovement = true;
    }

    private static void HotSwitch()
    {
        foreach (bool reversed in new[] { false, true })
        {
            Config.SmoothMovement = false;
            var legacy = StartMove();
            var smooth = StartMove();
            legacy.MoveFrame.Reversed = smooth.MoveFrame.Reversed = reversed;
            Update(legacy, 460, true);
            Config.SmoothMovement = true;
            Update(smooth, 460, true);
            Update(smooth, 549, false);
            int drawnFrame = smooth.DrawFrame;
            Config.SmoothMovement = false;
            Update(smooth, 550, false);
            Check(smooth.MovingOffSet == legacy.MovingOffSet && !smooth.MovingOffSet.IsEmpty,
                "hot disable uses last animation tick's stepped offset after crossing a frame boundary: " + smooth.MovingOffSet);
            Check(smooth.FrameIndex == legacy.FrameIndex && smooth.DrawFrame == drawnFrame, "hot disable leaves the drawn frame unchanged");
            Update(smooth, 560, true);
            ExpectOffset(0, smooth, "next tick advances stepped offset normally");
        }

        var obj = StartMove();
        Config.SmoothMovement = true;
        Update(obj, 460, true);
        obj.SetAction(Move(4)); // New segment has not yet had an animation tick.
        Update(obj, 470, false);
        Config.SmoothMovement = false;
        Update(obj, 480, false);
        ExpectOffset(-16, obj, "hot disable between actions retains the last stepped offset until the next tick");
        Check(obj.FrameIndex == -1, "hot disable on a new action does not advance its sprite");

        obj = StartMove();
        Config.SmoothMovement = true;
        Update(obj, 460, true);
        typeof(MapObject).GetMethod("CancelSmoothMovement", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(obj, null);
        Config.SmoothMovement = false;
        Update(obj, 550, false);
        ExpectOffset(0, obj, "hot disable after a map reset cannot restore an old camera offset");
    }

    private static void RunCadence()
    {
        var map = Empty<MapControl>();
        GC.SuppressFinalize(map);
        map.FLayer = Empty<MapControl.Floor>();
        GC.SuppressFinalize(map.FLayer);
        GameScene.Game.MapControl = map;
        var user = Empty<UserObject>();
        typeof(GameScene).GetField("_User", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(GameScene.Game, user);
        user.VisibleBuffs = new List<BuffType>();
        user.ActionQueue = new List<ObjectAction>();
        user.Frames = new Dictionary<MirAnimation, Frame> { [MirAnimation.Running] = new Frame(10, 6, 10, TimeSpan.FromMilliseconds(100)) };
        Config.SmoothMovement = true;
        CEnvir.Now = Start;
        user.SetFrame(Move(2));
        user.Direction = MirDirection.Right;
        user.MoveDistance = 2;
        Update(user, 0, false);
        ExpectOffset(-96, user, "off-tick run begins exactly at its source");
        Check(user.FrameIndex == 0 && user.DrawFrame == 10 + 10*(int)MirDirection.Right,
            "off-tick run initializes its first sprite and direction immediately");
        Update(user, 130, false);
        Check(user.FrameIndex == 0, "subsequent off-tick renders do not advance animation");
        Update(user, 130, true);
        Check(user.FrameIndex == 1, "subsequent MoveFrame advances animation normally");

        typeof(UserObject).GetField("_Stats", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(user, new Stats());
        user.CurrentLocation = new Point(2, 0);
        map.Width = 5;
        map.Height = 1;
        map.Cells = new Cell[5, 1];
        map.Cells[3, 0] = new Cell();
        map.Cells[4, 0] = new Cell();
        var canContinue = typeof(MapControl).GetMethod("CanContinueRun", BindingFlags.Instance | BindingFlags.NonPublic);
        bool Ready() => (bool)canContinue.Invoke(map, new object[] { MirDirection.Right });
        var boundary = Start.AddMilliseconds(600);
        user.NextActionTime = user.MoveTime = user.ServerTime = boundary;
        CEnvir.Now = boundary.AddTicks(-1);
        Check(!Ready(), "a run cannot continue before its normal movement deadlines");
        CEnvir.Now = boundary;
        Check(Ready(), "an acknowledged two-cell run can continue off tick at the deadline");
        user.ServerTime = boundary.AddMilliseconds(80);
        Check(!Ready(), "a delayed server acknowledgement still blocks continuation");
        user.ServerTime = boundary;
        user.MoveTime = boundary.AddMilliseconds(1);
        Check(!Ready(), "the movement cooldown still blocks continuation");
        user.MoveTime = boundary;
        user.NextActionTime = boundary.AddMilliseconds(300);
        Check(!Ready(), "a longer action cooldown still blocks continuation");
        user.NextActionTime = boundary;
        user.NextRunTime = boundary.AddMilliseconds(1);
        Check(!Ready(), "run cooldown cannot trigger an off-tick walk");
        user.NextRunTime = boundary;
        user.BagWeight = 1;
        Check(!Ready(), "overweight cannot trigger an off-tick walk");
        user.BagWeight = 0;
        user.ActionQueue.Add(Move(4));
        Check(!Ready(), "queued actions take priority over off-tick continuation");
        user.ActionQueue.Clear();
        user.Horse = HorseType.Brown;
        Check(!Ready(), "mounted movement retains its old cadence");
        user.Horse = HorseType.None;
        user.VisibleBuffs.Add(BuffType.Cloak);
        Check(!Ready(), "cloaked movement retains its old cadence");
        user.VisibleBuffs.Clear();
        foreach (int x in new[] { 3, 4 })
        {
            map.Cells[x, 0].Flag = true;
            Check(!Ready(), "either blocked cell prevents off-tick continuation");
            map.Cells[x, 0].Flag = false;
        }
        Check(Ready(), "clearing blockers restores the off-tick path");
        Config.SmoothMovement = false;
        Check(!Ready(), "disabling smooth movement disables off-tick continuation");
        Update(user, 140, false);
        ExpectOffset(-64, user, "hot disable uses cached stepped offset for the running animation");
        typeof(GameScene).GetField("_User", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(GameScene.Game, null);
        GameScene.Game.MapControl = null;
    }

    private static void ForegroundOcclusion()
    {
        foreach (var direction in new[] { MirDirection.Up, MirDirection.UpLeft, MirDirection.UpRight })
        {
            Config.SmoothMovement = false;
            var legacy = StartMove();
            var smooth = StartMove();
            Point source = new Point(5, 5);
            Point destination = Functions.Move(source, direction, 2);
            var action = new ObjectAction(MirAction.Moving, direction, destination, 2, MagicType.None);
            legacy.SetAction(action);
            smooth.SetAction(action);

            Update(legacy, 460, true);
            Config.SmoothMovement = true;
            Update(smooth, 460, true);
            Check(legacy.RenderY == source.Y && smooth.RenderY == source.Y, direction + ": before the last sprite tick both actors are in front of the middle row");
            Update(smooth, 520, false);
            Check(!smooth.MovingOffSet.IsEmpty && smooth.FrameIndex == 4 && smooth.RenderY == source.Y,
                direction + ": wall time alone does not switch the foreground order");

            Config.SmoothMovement = false;
            Update(legacy, 530, true);
            Config.SmoothMovement = true;
            Update(smooth, 530, true);
            Check(legacy.MovingOffSet.IsEmpty && !smooth.MovingOffSet.IsEmpty, direction + ": movement pixels should still interpolate on the final sprite frame");
            Check(smooth.FrameIndex == 5 && legacy.RenderY == destination.Y && smooth.RenderY == legacy.RenderY,
                direction + ": last sprite tick must draw the moving actor behind the intervening foreground row");
            Update(smooth, 565, false);
            Check(smooth.RenderY == destination.Y && !smooth.MovingOffSet.IsEmpty, direction + ": between ticks the depth has already switched, but the sprite still scrolls");

            smooth = StartMove();
            smooth.SetAction(action);
            Update(smooth, 460, true);
            Update(smooth, 598, false); // Delayed tick; pixel truncation already reached zero.
            Check(smooth.MovingOffSet.IsEmpty && smooth.FrameIndex == 4 && smooth.RenderY == source.Y,
                direction + ": quantized zero must not advance depth before the sprite tick");
        }
        Config.SmoothMovement = false;
    }

    private static unsafe void ItemHit()
    {
        var map = Empty<MapControl>();
        GC.SuppressFinalize(map);
        GameScene.Game.MapControl = map;
        var user = Empty<UserObject>();
        typeof(GameScene).GetField("_User", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(GameScene.Game, user);
        MapControl.OffSetX = MapControl.OffSetY = 0;
        map.Width = map.Height = 8;
        map.Cells = new Cell[8, 8];
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
                map.Cells[x, y] = new Cell();

        // A 12x8 BC1 image with an empty top-left block. Item drawing ignores asset offsets.
        byte* pixels = stackalloc byte[48];
        for (int i = 0; i < 48; i++) pixels[i] = 0;
        for (int i = 8; i < 48; i += 8) pixels[i] = 1;
        var image = Empty<MirImage>();
        image.Width = 12;
        image.Height = 8;
        image.OffSetX = 9;
        image.OffSetY = -7;
        image.ImageData = pixels;
        typeof(MirImage).GetProperty("ImageValid").SetValue(image, true);
        var body = Empty<MirLibrary>();
        body.Loaded = true;
        body.Images = new[] { image };
        var itemInfo = new ItemInfo { Image = 0 };
        var crossed = GroundItem(3, body, itemInfo);
        var logical = GroundItem(4, body, itemInfo);
        map.Cells[3, 3].Objects = new List<MapObject> { crossed };
        map.Cells[4, 3].Objects = new List<MapObject> { logical };
        map.MouseLocation = new Point(196, 112);
        Check(map.MapLocation == new Point(4, 3), "movement command cell stays logical during scrolling");
        map.CheckCursor();
        Check(MapObject.MouseObject == crossed, "visible drop is picked across the logical cell boundary over another drop");
        Check(crossed.MouseOver(map.MouseLocation), "opaque center hits without applying asset offsets");
        Check(!crossed.MouseOver(new Point(190, 108)) && !crossed.MouseOver(new Point(202, 112)),
            "transparent and out-of-bounds pixels do not hit");

        var actor = new FixtureObject();
        map.Cells[4, 3].Objects.Add(actor);
        map.CheckCursor();
        Check(MapObject.MouseObject == crossed, "visual drop beats actor fallback in the unrelated logical cell");
        actor.Hit = true;
        map.CheckCursor();
        Check(MapObject.MouseObject == actor, "matching actor sprite keeps priority over a drop");
        map.Cells[4, 3].Objects.Remove(actor);
        map.MouseLocation = new Point(220, 101);
        map.CheckCursor();
        Check(MapObject.MouseObject == logical, "old tile fallback remains when there is no visual hit");

        map.MouseLocation = new Point(196, 112);
        var top = GroundItem(3, body, itemInfo);
        map.Cells[3, 3].Objects.Add(top);
        map.CheckCursor();
        Check(MapObject.MouseObject == top, "stacked drops in one cell prefer the topmost drawn item");
        map.Cells[4, 3].Objects.Add(actor);
        actor.Hit = false;
        map.MouseLocation = new Point(220, 101);
        map.CheckCursor();
        Check(MapObject.MouseObject == actor, "unhit drop does not remove the old actor tile fallback");
        var missing = GroundItem(3, null, itemInfo);
        Check(!missing.MouseOver(map.MouseLocation), "missing texture cannot produce a visual hit");
    }

    private static ItemObject GroundItem(int x, MirLibrary body, ItemInfo info)
    {
        var item = Empty<ItemObject>();
        // Draw position for a +28 px camera translation; CurrentLocation remains on the map grid.
        item.DrawX = x * MapControl.CellWidth + 28;
        item.DrawY = 3 * MapControl.CellHeight;
        item.Item = new ClientUserItem(info, 1);
        item.BodyLibrary = body;
        return item;
    }

    private static void TraceHotSwitch()
    {
        const string log = "MovementTrace.log";
        const BindingFlags members = BindingFlags.NonPublic | BindingFlags.Public;
        var begin = typeof(CEnvir).GetMethod("BeginMovementTraceFrame", BindingFlags.Static | members);
        var property = typeof(CEnvir).GetProperty("CurrentMovementTrace", BindingFlags.Static | members);
        Config.MovementTrace = true;
        begin.Invoke(null, new object[] { GameScene.Game });
        var first = property.GetValue(null);
        Check(first != null, "trace starts on an enabled game frame");
        var present = first.GetType().GetMethod("Presented", BindingFlags.Instance | members);
        var floor = first.GetType().GetMethod("RecordFloor", BindingFlags.Instance | members);
        present.Invoke(first, new object[] { 0L });
        begin.Invoke(null, new object[] { GameScene.Game });
        floor.Invoke(first, new object[] { Stopwatch.Frequency / 1000 });
        present.Invoke(first, new object[] { Stopwatch.Frequency / 10 });

        Config.MovementTrace = false;
        begin.Invoke(null, new object[] { GameScene.Game });
        Check(property.GetValue(null) == null, "disabling trace stops before any draw or Present can record");
        string[] summaries = File.ReadAllLines(log);
        Check(summaries.Length == 1 && summaries[0].Contains("seconds=0.100 intervals=1 ") && summaries[0].Contains("floorRebuilds=1 "),
            "disable flushes exactly the previous enabled interval and its floor work");
        begin.Invoke(null, new object[] { GameScene.Game });
        Check(property.GetValue(null) == null && File.ReadAllLines(log).Length == 1, "disabled frames do not start or flush another trace");

        Config.MovementTrace = true;
        begin.Invoke(null, new object[] { GameScene.Game });
        var restarted = property.GetValue(null);
        Check(restarted != null && !ReferenceEquals(restarted, first), "re-enable starts a fresh trace in the same scene");
        present.Invoke(restarted, new object[] { Stopwatch.Frequency * 60 });
        begin.Invoke(null, new object[] { GameScene.Game });
        present.Invoke(restarted, new object[] { Stopwatch.Frequency * 60 + Stopwatch.Frequency / 5 });
        Config.MovementTrace = false;
        begin.Invoke(null, new object[] { GameScene.Game });
        summaries = File.ReadAllLines(log);
        Check(summaries.Length == 2 && summaries[1].Contains("seconds=0.200 intervals=1 ") && summaries[1].Contains("floorRebuilds=0 "),
            "restarted trace excludes the disabled window and previous frame counters");
    }

    private static void SceneryShadowSelection()
    {
        var useAlpha = (Func<LibraryFile, int, bool>)Delegate.CreateDelegate(typeof(Func<LibraryFile, int, bool>),
            typeof(MapControl).GetMethod("UseAlphaMapShadow", BindingFlags.Static | BindingFlags.NonPublic));
        foreach (bool smooth in new[] { false, true })
        {
            Config.SmoothMovement = smooth;
            Check(useAlpha(LibraryFile.Housesc, 7083) == smooth, "west house tall shadow follows the smooth switch");
            Check(useAlpha(LibraryFile.Housesc, 7086) == smooth, "west house floor shadow follows the smooth switch");
            Check(useAlpha(LibraryFile.SmObjectsc, 3971) == smooth, "east tree shadow follows the smooth switch");
            Check(useAlpha(LibraryFile.SmObjectsc, 4257) == smooth, "east foreground tree shadow follows the smooth switch");
            Check(useAlpha(LibraryFile.Wood_SmObjectsc, 2681) == smooth, "east shelter shadow follows the smooth switch");
            Check(useAlpha(LibraryFile.Wood_SmObjectsc, 2619) == smooth, "east shelter floor shadow follows the smooth switch");
            foreach (int tile in new[] { 5926, 5927, 5928 })
                Check(useAlpha(LibraryFile.Housesc, tile) == smooth, "northeast gate shadow follows the smooth switch: " + tile);
            Check(!useAlpha(LibraryFile.Housesc, 5925) && !useAlpha(LibraryFile.Housesc, 5929), "gate selection does not include adjacent indices");
            Check(!useAlpha(LibraryFile.Wood_Housesc, 5928), "gate selection does not include the same index in another library");
            Check(!useAlpha(LibraryFile.Wood_Housesc, 2681), "shadow eligibility uses the library, not only the index");
            foreach (int tile in Enumerable.Range(4012, 10).Concat(Enumerable.Range(4024, 10)).Concat(new[] { 4732, 4733, 4734, 6933, 6943 }))
                Check(useAlpha(LibraryFile.SmObjectsc, tile) == smooth, "Bichon tree and edge shadows follow smooth: " + tile);
            foreach (int tile in Enumerable.Range(7604, 6))
                Check(useAlpha(LibraryFile.Housesc, tile) == smooth, "Bichon facade and floor shadows follow smooth: " + tile);
            Check(!useAlpha(LibraryFile.SmObjectsc, 4011) && !useAlpha(LibraryFile.SmObjectsc, 4022)
                && !useAlpha(LibraryFile.SmObjectsc, 4034), "neighboring unverified tree indices are not selected");
            Check(!useAlpha(LibraryFile.Housesc, 7603) && !useAlpha(LibraryFile.Wood_Housesc, 7605), "Bichon shadow classification is limited to the confirmed house sprites");
        }
        Config.SmoothMovement = false;
    }

    private static void GlobalMapShadowSelection()
    {
        var getMode = typeof(MapControl).GetMethod("GetMapShadowMode", BindingFlags.Static | BindingFlags.NonPublic);
        string Mode(LibraryFile file, int tile) => getMode.Invoke(null, new object[] { file, tile }).ToString();
        foreach (bool smooth in new[] { false, true })
        foreach (bool trial in new[] { false, true })
        {
            Config.SmoothMovement = smooth;
            Config.GlobalMapShadowTrial = trial;
            Check(Mode(LibraryFile.Housesc, 5928) == (smooth ? "Verified" : "Original"), "known shadow keeps its verified mode");
            Check(Mode(LibraryFile.SmObjectsc, 800) == (smooth && trial ? "Trial" : "Original"), "unknown ordinary tile needs both switches");
            Check(Mode(LibraryFile.Tilesc, 800) == "Original", "base tiles remain excluded from the trial");
            Check(Mode(LibraryFile.Housesc, -1) == "Original", "invalid index is never classified");
        }
        Config.GlobalMapShadowTrial = Config.SmoothMovement = false;
    }

    private static void PanyaVillageShadowSelection()
    {
        var getMode = typeof(MapControl).GetMethod("GetMapShadowMode", BindingFlags.Static | BindingFlags.NonPublic);
        string Mode(LibraryFile file, int tile) => getMode.Invoke(null, new object[] { file, tile }).ToString();
        foreach (bool smooth in new[] { false, true })
        foreach (bool trial in new[] { false, true })
        {
            Config.SmoothMovement = smooth;
            Config.GlobalMapShadowTrial = trial;
            foreach (int tile in Enumerable.Range(2943, 10).Concat(Enumerable.Range(3051, 7)).Concat(Enumerable.Range(3061, 8)))
                Check(Mode(LibraryFile.SmObjectsc, tile) == (smooth ? "Verified" : "Original"), "Panya village tree shadow follows smooth: " + tile);
            string unverified = smooth && trial ? "Trial" : "Original";
            foreach (int tile in new[] { 2942, 2953, 3050, 3058, 3060, 3069 })
                Check(Mode(LibraryFile.SmObjectsc, tile) == unverified, "unverified neighboring Panya art stays outside the allowlist: " + tile);
            Check(Mode(LibraryFile.Housesc, 3052) == unverified, "Panya tree shadow selection is limited to the verified library");
        }
        Config.SmoothMovement = Config.GlobalMapShadowTrial = false;
    }

    private static void EastShelterShadowSelection()
    {
        var getMode = typeof(MapControl).GetMethod("GetMapShadowMode", BindingFlags.Static | BindingFlags.NonPublic);
        string Mode(LibraryFile file, int tile) => getMode.Invoke(null, new object[] { file, tile }).ToString();
        foreach (bool smooth in new[] { false, true })
        foreach (bool trial in new[] { false, true })
        {
            Config.SmoothMovement = smooth;
            Config.GlobalMapShadowTrial = trial;
            foreach (int tile in new[] { 2614, 2615, 2616, 2617, 2623, 2624, 2633, 2637, 2647, 2648, 2649, 2655, 2656, 2657, 2663, 2669, 2684, 2685, 2686, 2687, 2688 })
                Check(Mode(LibraryFile.Wood_SmObjectsc, tile) == (smooth ? "VerifiedBaked" : "Original"), "east shelter baked projection follows smooth: " + tile);
            foreach (int tile in new[] { 5207, 5209, 5210, 5212, 5213, 5217, 5218, 5220, 5221, 5223, 5224 })
                Check(Mode(LibraryFile.SmObjectsc, tile) == (smooth ? "Verified" : "Original"), "east shelter tree fringe follows smooth: " + tile);
            Check(Mode(LibraryFile.Wood_SmObjectsc, 2619) == (smooth ? "Verified" : "Original"), "existing transparent-only shelter tile is not descreened");
            Check(Mode(LibraryFile.SmObjectsc, 5219) == (smooth && trial ? "Trial" : "Original"), "unverified adjacent tree art remains outside the allowlist");
            Check(Mode(LibraryFile.Housesc, 2648) == (smooth && trial ? "Trial" : "Original"), "baked projection mode is specific to the verified library");
        }
        Config.SmoothMovement = Config.GlobalMapShadowTrial = false;
    }

    private static void NpcShadowSelection()
    {
        var getMode = typeof(NPCObject).GetMethod("GetBodyShadowMode", BindingFlags.Static | BindingFlags.NonPublic);
        Check(getMode != null, "NPC body has a dedicated shadow selection");
        string Mode(int frame) => getMode.Invoke(null, new object[] { frame }).ToString();
        foreach (bool smooth in new[] { false, true })
        foreach (bool trial in new[] { false, true })
        {
            Config.SmoothMovement = smooth;
            Config.GlobalMapShadowTrial = trial;
            var groups = new (int first, int count)[]
            {
                (600, 4), (1400, 4), (5100, 4), (5200, 4), (5900, 4),
                (11800, 6), (11900, 6), (12000, 6), (15600, 16), (20200, 4),
                (21000, 1), (21100, 1), (21300, 1), (23400, 1),
            };
            foreach (var group in groups)
            {
                foreach (int frame in Enumerable.Range(group.first, group.count))
                    Check(Mode(frame) == (smooth ? "Verified" : "Original"), "verified NPC shadow follows only smooth movement: " + frame);
                Check(Mode(group.first - 1) == "Original" && Mode(group.first + group.count) == "Original",
                    "unverified frames adjacent to NPC shadow range stay original: " + group.first);
            }
            foreach (int frame in new[] { -1, 200, 5700, 12100, 23500 })
                Check(Mode(frame) == "Original", "the map trial must not classify other NPC frames: " + frame);
        }
        Config.SmoothMovement = Config.GlobalMapShadowTrial = false;
    }

    private static void CameraProjection(MapControl map, UserObject user)
    {
        var scene = GameScene.Game;
        scene.Observer = false;
        user.DamageList = new List<DamageInfo>();
        user.Buffs = new List<ClientBuffInfo>();
        typeof(UserObject).GetField("_Stats", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(user, new Stats());
        user.ActionQueue.Clear();
        MapControl.OffSetX = 10;
        MapControl.OffSetY = 8;

        var process = typeof(GameScene).GetMethod("ProcessMapObjectsAndEffects", BindingFlags.Instance | BindingFlags.NonPublic);
        foreach (bool smooth in new[] { false, true })
        {
            Config.SmoothMovement = smooth;
            var mover = StartMove();
            mover.Direction = MirDirection.DownRight;
            user.SetFrame(Move(2));
            user.Direction = MirDirection.DownRight;
            user.MovingOffSet = new Point(7, 11); // Previous frame's camera, intentionally different.

            var fixedObject = new FixtureObject { CurrentLocation = new Point(1, 1) };
            map.Objects = new List<MapObject> { mover, fixedObject, user };
            map.Effects = new List<MirEffect>();
            var attached = new MirEffect(0, 6, TimeSpan.FromMilliseconds(100), default(LibraryFile), 0, 0, Color.White)
            {
                Target = mover,
                AdditionalOffSet = new Point(3, -4)
            };
            var ground = new MirEffect(0, 6, TimeSpan.FromMilliseconds(100), default(LibraryFile), 0, 0, Color.White)
            {
                MapTarget = fixedObject.CurrentLocation
            };

            CEnvir.Now = Start.AddMilliseconds(smooth ? 125 : 200);
            scene.MoveFrame = !smooth;
            process.Invoke(scene, null);

            Point camera = smooth ? new Point(-76, -50) : new Point(-48, -32);
            Check(user.MovingOffSet == camera, "camera update runs in the first phase");
            Check(user.DrawX == 480 && user.DrawY == 256, "camera owner stays centered");
            Check(mover.DrawX == 576 && mover.DrawY == 256, "same-direction mover before the camera owner stays aligned");
            Check(fixedObject.DrawX == 528 - camera.X && fixedObject.DrawY == 288 - camera.Y,
                "stationary object uses the current camera in both axes");
            Check(attached.DrawX == mover.DrawX + 3 && attached.DrawY == mover.DrawY - 4,
                "attached effect uses the same-frame object position");
            Check(ground.DrawX == fixedObject.DrawX && ground.DrawY == fixedObject.DrawY,
                "map-targeted effect and stationary object use the same camera");
        }
    }
}
