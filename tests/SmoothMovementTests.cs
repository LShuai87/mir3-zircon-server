using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Runtime.Serialization;
using Client.Envir;
using Client.Models;
using Client.Scenes;
using Client.Scenes.Views;
using Library;

internal static class SmoothMovementTests
{
    private static readonly DateTime Start = new DateTime(2026, 1, 1);
    private static int _checks;

    private sealed class FixtureObject : MapObject
    {
        internal MirAnimation MoveAnimation = MirAnimation.Walking;
        internal Frame MoveFrame = new Frame(10, 6, 10, TimeSpan.FromMilliseconds(100));
        public override ObjectType Race => ObjectType.Monster;
        public override bool MouseOver(Point point) => false;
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

    public static void Main()
    {
        GameScene.Game = Empty<GameScene>();
        GC.SuppressFinalize(GameScene.Game);
        Check(!Config.SmoothMovement, "SmoothMovement defaults to off");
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
        Update(user, 125, false);
        ExpectOffset(-56, user, "observed user follows remote speedup");
        Check(user.FrameIndex == -1 && user.ActionQueue.Count == 2, "off-tick observed user only updates offset");
        CameraProjection(map, user);
        Console.WriteLine("SmoothMovement: PASS ({0} checks).", _checks);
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
