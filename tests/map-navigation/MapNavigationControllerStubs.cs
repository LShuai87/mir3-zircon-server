// Production controller/search/gate/DTO compile unchanged; only scene/transport boundaries are fake.
using System;
using System.Collections.Generic;
using System.Drawing;
using Client.Navigation;
using Library;
namespace Library
{
    public enum MagicType { None }
    public enum MirDirection { Up, UpRight, Right, DownRight, Down, DownLeft, Left, UpLeft }
    public enum MessageType { Hint }
    public enum ObjectType { Player, Monster, NPC }
    [Flags] public enum PoisonType { None = 0, Paralysis = 1, WraithGrip = 2 }
    public enum BuffType { None, DragonRepulse, FrostBite }
    public sealed class MapInfo { public int Index { get; set; } }
    public sealed class MapRegion
    {
        public MapInfo Map { get; set; }
        public List<Point> PointList { get; set; }
        public readonly List<Point> RegionPoints = new List<Point>();
        public int GetPointsCalls { get; private set; }
        public List<Point> GetPoints(int width)
        {
            if (width <= 0) throw new InvalidOperationException("Region queried before map width initialized.");
            GetPointsCalls++;
            return PointList ?? (PointList = new List<Point>(RegionPoints));
        }
    }
    public sealed class MovementInfo { public MapRegion SourceRegion { get; set; } }
    public sealed class BindingList<T> { public readonly List<T> Binding = new List<T>(); }
    public static class Globals { public static readonly BindingList<MovementInfo> MovementInfoList = new BindingList<MovementInfo>(); }
    public static class Functions
    {
        private static readonly int[] X = { 0, 1, 1, 1, 0, -1, -1, -1 };
        private static readonly int[] Y = { -1, -1, 0, 1, 1, 1, 0, -1 };
        public static Point Move(Point point, MirDirection direction, int distance = 1)
        { return new Point(point.X + X[(int)direction] * distance, point.Y + Y[(int)direction] * distance); }
        public static MirDirection ShiftDirection(MirDirection direction, int shift)
        { return (MirDirection)(((int)direction + shift + 8) % 8); }
        public static MirDirection DirectionFromPoint(Point start, Point end)
        {
            int x = Math.Sign(end.X - start.X), y = Math.Sign(end.Y - start.Y);
            for (int index = 0; index < 8; index++) if (X[index] == x && Y[index] == y) return (MirDirection)index;
            return MirDirection.Up;
        }
        public static int Distance(Point start, Point end)
        { return Math.Max(Math.Abs(start.X - end.X), Math.Abs(start.Y - end.Y)); }
    }
}
namespace Library.Network { public abstract class Packet { } }
namespace Client.Envir
{
    public sealed class StubConnection { public bool Disconnecting { get; set; } }
    public static class CEnvir
    {
        public static DateTime Now { get; set; }
        public static StubConnection Connection { get; set; }
        public static bool GameUiOperationsBlocked { get; set; }
        public static readonly List<object> Packets = new List<object>();
        public static void Enqueue(object packet) { Packets.Add(packet); }
    }
}
namespace Client.Models
{
    public class MapObject
    {
        public static MapObject TargetObject { get; set; }
        public static MapObject MagicObject { get; set; }
        public uint ObjectID { get; set; }
        public ObjectType Race { get; set; }
        public Point CurrentLocation { get; set; }
        public virtual bool Blocking { get; set; }
        public bool Dead { get; set; }
    }
    public sealed class StubBuff { public BuffType Type { get; set; } }
    public sealed class UserObject : MapObject
    {
        public object MagicAction { get; set; }
        public DateTime ServerTime { get; set; }
        public PoisonType Poison { get; set; }
        public readonly List<StubBuff> Buffs = new List<StubBuff>();
    }
}
namespace Client.Scenes.Views
{
    public sealed class Cell
    {
        public bool Flag { get; set; }
        public readonly List<Client.Models.MapObject> Objects = new List<Client.Models.MapObject>();
    }
    public sealed class StubMove { public Point Start, End; public MirDirection Direction; public int Distance; }
    public sealed class MapControl
    {
        public MapInfo MapInfo { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public Cell[,] Cells { get; set; }
        public readonly List<Client.Models.MapObject> Objects = new List<Client.Models.MapObject>();
        public bool Mining { get; set; }
        public System.Windows.Forms.MouseButtons MapButtons { get; set; }
        public int NavigationStepLimit { get; set; } = 2;
        public Client.Scenes.GameScene Scene { get; set; }
        public bool AllowActualSend { get; set; } = true;
        public int AttemptCount { get; private set; }
        public readonly List<StubMove> Moves = new List<StubMove>();
        public void TryNavigationMove(MirDirection direction, int distance)
        {
            AttemptCount++;
            // Match AttemptAction's intent callback even if action gates reject it.
            Scene.Navigation.ActionIntent();
            if (!AllowActualSend) return;
            Point start = Scene.User.CurrentLocation;
            Point end = Functions.Move(start, direction, distance);
            // Match prediction before the actual C.Move enqueue + MoveSent hook.
            Scene.User.CurrentLocation = end;
            Moves.Add(new StubMove { Start = start, End = end, Direction = direction, Distance = distance });
            Scene.Navigation.MoveSent(end, direction, distance);
            Scene.User.ServerTime = Client.Envir.CEnvir.Now.AddSeconds(5);
        }
    }
    public sealed class BigMapDialog { public bool IsVisible { get; set; } }
}
namespace Client.Scenes
{
    public sealed class GameScene
    {
        public bool Observer { get; set; }
        public bool AutoRun { get; set; }
        public bool MoveFrame { get; set; } = true;
        public Client.Models.UserObject User { get; set; }
        public Client.Scenes.Views.MapControl MapControl { get; set; }
        public Client.Scenes.Views.BigMapDialog BigMapBox { get; set; }
        public MapNavigationController Navigation { get; set; }
        public readonly List<string> Hints = new List<string>();
        public void ReceiveChat(string message, MessageType type) { Hints.Add(message); }
    }
}