// Offline only: compiles real controller/search/gate/DTO source unchanged except reviewed fixes. Scene, movement prediction, clock and wire boundaries are stubs; no live server or UI. Independent BFS checks NPC goal optimality.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Client.Envir;
using Client.Models;
using Client.Navigation;
using Client.Scenes;
using Client.Scenes.Views;
using Library;
using Library.Network;
using C = Library.Network.ClientPackets;
using S = Library.Network.ServerPackets;

internal static class MapNavigationControllerTests
{
    private static int assertions, failures, tests;
    private static void Check(bool condition, string message)
    { assertions++; if (!condition) throw new Exception(message); }
    private static Point P(int x, int y) { return new Point(x, y); }
    private static void Test(string name, Action test)
    {
        tests++;
        try { test(); Console.WriteLine("PASS " + name); }
        catch (Exception error) { failures++; Console.WriteLine("FAIL " + name + ": " + error.Message); }
    }
    public static int Main()
    {
        Console.WriteLine("Controller process: " + (IntPtr.Size * 8) + " bit; real controller/search/gate/DTO, stub scene/transport.");
        Test("Begin clears manual intents; own movement does not interrupt", BeginAndIntent);
        Test("Arrival and cursor advance require actual move ACK", ArrivalOnlyAfterAck);
        Test("New target waits for old ACK and replans from confirmed end", ReplacementAck);
        Test("Retired refusal retries replacement without displacement cancellation", ReplacementRefusal);
        Test("Wrong-location refusal cancels and releases gate", WrongRefusal);
        Test("Cancellation and invalid replacement never resurrect old route", Cancellation);
        Test("Refused AttemptAction creates no pending packet; five second stall stops", ActionStall);
        Test("Active pending timeout clears gate", ActiveTimeout);
        Test("Cancelled pending timeout cannot poison next navigation", CancelledTimeout);
        Test("Dynamic blocker retries after bounded delay", DynamicRetry);
        Test("Repeated dynamic blockage has finite retry count", RetryLimit);
        Test("Search occupancy snapshot and live movement checks", OccupancySnapshot);
        Test("NPC chooses shortest reachable adjacent goal", NpcMultiGoals);
        Test("Already adjacent NPC finishes without movement or dialogue packet", NpcAdjacent);
        Test("Map epoch rejects same-map stale directory and duplicate response", DirectoryEpoch);
        Test("Directory request dedup, filtering, rate limit and empty success", DirectoryLifecycle);
        Test("NPC directory expires at fifteen seconds despite move progress", DirectoryExpiry);
        Test("NPC move while packet pending waits then replans", NpcMovesInFlight);
        Test("Visible NPC overrides by ObjectID and never configuration index", VisibleNpcIdentity);
        Test("NPC unseen arrival waits; pre-arrival request cannot confirm", NpcArrivalOldRequest);
        Test("NPC unseen arrival accepts post-arrival fresh request", NpcArrivalFreshRequest);
        Test("NPC confirmation requires visible same ID alive instance", NpcArrivalVisible);
        Test("NPC fresh confirmation moved position resumes planning", NpcArrivalMoved);
        Test("NPC arrival confirmation timeout is twelve seconds", NpcArrivalTimeout);
        Test("Retired arrival request cannot confirm replacement navigation", NpcArrivalRetiredRequest);
        Test("Retired move timeout while replacement waits releases gate", ReplacementTimeout);
        Test("Expired cancelled gate cleared even with no idle Tick", CancelledTimeoutWithoutTick);
        Test("Null PointList portals excluded; starting portal can be left", PortalPoints);
        Test("State changes, active-only interrupt, map reset and disposal", StateChanges);
        Console.WriteLine(tests + " tests, " + assertions + " assertions, " + failures + " failures.");
        return failures == 0 ? 0 : 1;
    }

    private sealed class Fixture : IDisposable
    {
        public readonly GameScene Scene;
        public MapControl Map { get { return Scene.MapControl; } }
        public UserObject User { get { return Scene.User; } }
        public MapNavigationController Nav { get { return Scene.Navigation; } }
        public Fixture(int width = 16, int height = 9, int startX = 1, int startY = 4)
        {
            CEnvir.Now = new DateTime(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc);
            CEnvir.Connection = new StubConnection(); CEnvir.GameUiOperationsBlocked = false;
            CEnvir.Packets.Clear(); Globals.MovementInfoList.Binding.Clear();
            MapObject.TargetObject = MapObject.MagicObject = null;
            Scene = new GameScene { User = new UserObject { ObjectID = 7, Race = ObjectType.Player,
                Blocking = true, CurrentLocation = P(startX, startY) }, BigMapBox = new BigMapDialog() };
            Scene.MapControl = new MapControl { Width = width, Height = height,
                MapInfo = new MapInfo { Index = 42 }, Cells = new Cell[width, height], Scene = Scene };
            for (int x = 0; x < width; x++) for (int y = 0; y < height; y++) Map.Cells[x, y] = new Cell();
            Map.Objects.Add(User); Map.Cells[startX, startY].Objects.Add(User);
            Scene.Navigation = new MapNavigationController(Scene); Nav.MapChanged();
        }
        public void Advance(int ms) { CEnvir.Now = CEnvir.Now.AddMilliseconds(ms); }
        public void Plan()
        {
            for (int step = 0; step < 1000 && Nav.Active && Nav.Route.Count == 0; step++) Nav.Tick();
        }
        public void Navigate(Point point)
        {
            Nav.NavigateTo(point); Plan();
            Check(Nav.Active && Nav.Route.Count > 1, "Expected planned route: " + Nav.StatusText);
        }
        public StubMove Send()
        {
            int count = Map.Moves.Count; Nav.ProcessMovement();
            Check(Map.Moves.Count == count + 1, "Expected one actual move: " + Nav.StatusText);
            return Map.Moves.Last();
        }
        public void Ack(StubMove move)
        {
            Nav.MoveAcknowledged(move.End, move.Direction, move.Distance);
            User.CurrentLocation = move.End; User.ServerTime = DateTime.MinValue;
        }
        public bool Reject(StubMove move, Point? location = null)
        {
            Point corrected = location ?? move.Start;
            bool recognized = Nav.MoveRejected(corrected);
            User.CurrentLocation = corrected; User.ServerTime = DateTime.MinValue;
            if (!recognized) Nav.Cancel("Displacement hook");
            return recognized;
        }
        public MapObject Block(Point point, uint id = 900, ObjectType race = ObjectType.Monster)
        {
            var obj = new MapObject { ObjectID = id, Race = race, Blocking = true, CurrentLocation = point };
            Map.Objects.Add(obj); Map.Cells[point.X, point.Y].Objects.Add(obj); return obj;
        }
        public void Remove(MapObject obj)
        { Map.Objects.Remove(obj); foreach (var cell in Map.Cells) cell.Objects.Remove(obj); }
        public C.MapNpcListRequest Request()
        { Nav.RefreshDirectory(); return CEnvir.Packets.OfType<C.MapNpcListRequest>().Last(); }
        public void Respond(C.MapNpcListRequest request, params MapNpcEntry[] entries)
        { Nav.DirectoryReceived(new S.MapNpcListResponse { RequestId = request.RequestId, MapIndex = request.MapIndex,
            Status = MapNpcListStatus.Success, Entries = entries.ToList() }); }
        public void Load(params MapNpcEntry[] entries) { Respond(Request(), entries); }
        public void Dispose() { Nav.Dispose(); }
    }
    private static MapNpcEntry Npc(uint id, Point point, int index = 77)
    { return new MapNpcEntry { ObjectId = id, NpcIndex = index, Name = "NPC " + id, Location = point }; }

    private static void BeginAndIntent()
    {
        using (var f = new Fixture())
        {
            f.Scene.AutoRun = true; f.Map.Mining = true; f.Map.MapButtons = MouseButtons.Right;
            f.User.MagicAction = new object(); MapObject.TargetObject = MapObject.MagicObject = new MapObject();
            f.Navigate(P(12, 4));
            Check(!f.Scene.AutoRun && !f.Map.Mining && f.Map.MapButtons == MouseButtons.None, "Manual movement flags not cleared");
            Check(f.User.MagicAction == null && MapObject.TargetObject == null && MapObject.MagicObject == null, "Target or spell intent retained");
            f.Send(); Check(f.Nav.Active, "Own AttemptAction cancelled navigation");
            f.Nav.ActionIntent(); Check(!f.Nav.Active, "External action did not cancel");
        }
    }
    private static void ArrivalOnlyAfterAck()
    {
        using (var f = new Fixture(5, 1, 1, 0))
        {
            f.Navigate(P(3, 0)); int before = f.Nav.Route.Count; var move = f.Send();
            Check(f.User.CurrentLocation == P(3, 0), "Stub did not simulate movement prediction");
            Check(f.Nav.Active && f.Nav.Route.Count == before && f.Scene.Hints.Count == 0, "Prediction advanced route or announced arrival");
            f.Nav.Tick(); f.Nav.ProcessMovement(); Check(f.Map.Moves.Count == 1, "Second packet sent before ACK");
            f.Ack(move); Check(!f.Nav.Active && f.Nav.Route.Count == 0 && f.Scene.Hints.Count == 1, "ACK did not finish arrival");
            f.Ack(move); Check(f.Scene.Hints.Count == 1, "Duplicate ACK announced arrival again");
        }
    }
    private static void ReplacementAck()
    {
        using (var f = new Fixture())
        {
            f.Navigate(P(12, 4)); var old = f.Send(); f.Nav.NavigateTo(P(4, 7));
            f.Nav.Tick(); f.Nav.ProcessMovement();
            Check(f.Nav.Active && f.Nav.Route.Count == 0 && f.Map.Moves.Count == 1, "Replacement advanced before retired ACK");
            f.Ack(old); f.Plan();
            Check(f.Nav.Active && f.Nav.Route.First() == old.End && f.Nav.Route.Last() == P(4, 7), "Replacement not planned from old confirmed end");
            var next = f.Send(); Check(next.Start == old.End, "New packet starts from stale location");
        }
    }
    private static void ReplacementRefusal()
    {
        using (var f = new Fixture())
        {
            f.Navigate(P(12, 4)); var old = f.Send(); f.Nav.Cancel(); f.Nav.NavigateTo(P(4, 7));
            Check(f.Reject(old), "Retired refusal not consumed as navigation correction");
            Check(f.Nav.Active && f.Nav.TargetLocation == P(4, 7), "Retired refusal cancelled replacement");
            f.Advance(299); f.Nav.Tick(); Check(f.Nav.Route.Count == 0, "Retry delay ignored");
            f.Advance(1); f.Plan(); Check(f.Nav.Route.First() == old.Start, "Retry did not use authoritative refusal location"); f.Send();
        }
    }
    private static void WrongRefusal()
    {
        using (var f = new Fixture())
        {
            f.Navigate(P(12, 4)); var old = f.Send(); f.Nav.NavigateTo(P(4, 7));
            Check(!f.Reject(old, P(2, 5)) && !f.Nav.Active, "Unrelated correction treated as retired refusal");
            f.Navigate(P(6, 7)); f.Send();
        }
    }
    private static void Cancellation()
    {
        using (var f = new Fixture())
        {
            f.Navigate(P(12, 4)); var old = f.Send(); f.Nav.Cancel(); f.Ack(old); f.Nav.Tick();
            Check(!f.Nav.Active && f.Nav.Route.Count == 0 && f.Map.Moves.Count == 1, "Cancelled route resurrected");
            f.Navigate(P(12, 4)); old = f.Send(); f.Nav.NavigateTo(P(-1, -1)); f.Ack(old); f.Nav.Tick();
            Check(!f.Nav.Active && f.Nav.Route.Count == 0, "Invalid replacement restored retired route");
        }
    }
    private static void ActionStall()
    {
        using (var f = new Fixture())
        {
            f.Navigate(P(12, 4)); f.Map.AllowActualSend = false; f.Nav.ProcessMovement(); f.Nav.ProcessMovement();
            Check(f.Map.AttemptCount == 2 && f.Map.Moves.Count == 0 && f.Nav.Active, "Rejected action created packet gate or cancelled itself");
            f.Advance(4999); f.Nav.Tick(); Check(f.Nav.Active, "Action stall cancelled before five seconds");
            f.Advance(1); f.Nav.Tick(); Check(!f.Nav.Active, "Action stall never expires");
            f.Map.AllowActualSend = true; f.Navigate(P(10, 4)); f.Send();
        }
    }
    private static void ActiveTimeout()
    {
        using (var f = new Fixture())
        {
            f.Navigate(P(12, 4)); f.Send(); f.Advance(4999); f.Nav.Tick(); Check(f.Nav.Active, "ACK timed out too early");
            f.Advance(1); f.Nav.Tick(); Check(!f.Nav.Active, "ACK timeout did not stop route");
            f.User.ServerTime = DateTime.MinValue; f.Navigate(P(12, 7)); f.Send();
        }
    }
    private static void CancelledTimeout()
    {
        using (var f = new Fixture())
        {
            f.Navigate(P(12, 4)); f.Send(); f.Nav.Cancel(); f.Advance(5001); f.Nav.Tick();
            f.User.ServerTime = DateTime.MinValue; f.Nav.NavigateTo(P(12, 7)); f.Plan();
            Check(f.Nav.Active && f.Nav.Route.Count > 1, "Expired retired packet cancelled fresh target: " + f.Nav.StatusText);
            f.Send();
        }
    }    private static void DynamicRetry()
    {
        using (var f = new Fixture(9, 1, 0, 0))
        {
            f.Navigate(P(8, 0)); var blocker = f.Block(P(1, 0)); f.Nav.ProcessMovement();
            Check(f.Nav.Active && f.Nav.Route.Count == 0 && f.Map.Moves.Count == 0, "Dynamic blocker not retried before send");
            f.Remove(blocker); f.Advance(299); f.Nav.Tick(); Check(f.Nav.Route.Count == 0, "Retry ran before delay");
            f.Advance(1); f.Plan(); var move = f.Send(); f.Ack(move);
            Check(f.Nav.Active && f.Nav.Route.First() == move.End, "Retry route did not advance after ACK");
        }
    }
    private static void RetryLimit()
    {
        using (var f = new Fixture(9, 1, 0, 0))
        {
            f.Navigate(P(8, 0));
            for (int attempt = 0; attempt < 4; attempt++)
            {
                var blocker = f.Block(P(1, 0)); f.Nav.ProcessMovement(); f.Remove(blocker);
                if (attempt < 3) { Check(f.Nav.Active, "Retry budget exhausted early"); f.Advance(300); f.Plan(); }
            }
            Check(!f.Nav.Active && f.Map.Moves.Count == 0, "Blocked route retries indefinitely");
        }
    }
    private static void OccupancySnapshot()
    {
        using (var f = new Fixture())
        {
            var blocker = f.Block(P(2, 4)); f.Nav.NavigateTo(P(10, 4)); f.Remove(blocker); f.Plan();
            Check(f.Nav.Active && !f.Nav.Route.Contains(P(2, 4)), "Search read live instead of snapshotted occupancy");
            f.Block(f.Nav.Route[1]); f.Nav.ProcessMovement();
            Check(f.Map.Moves.Count == 0 && f.Nav.Active && f.Nav.Route.Count == 0, "Movement ignored newly arrived blocker");
        }
    }
    // Independent BFS uses only eight-neighbor destination passability, equal edge cost.
    private static int ShortestDistance(Fixture f, Point start, HashSet<Point> goals, Point npcCell)
    {
        var seen = new HashSet<Point> { start }; var queue = new Queue<Tuple<Point, int>>();
        queue.Enqueue(Tuple.Create(start, 0));
        while (queue.Count > 0)
        {
            var current = queue.Dequeue(); if (goals.Contains(current.Item1)) return current.Item2;
            for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0) continue; Point p = P(current.Item1.X + dx, current.Item1.Y + dy);
                if (p.X < 0 || p.Y < 0 || p.X >= f.Map.Width || p.Y >= f.Map.Height ||
                    f.Map.Cells[p.X, p.Y].Flag || p == npcCell || !seen.Add(p)) continue;
                queue.Enqueue(Tuple.Create(p, current.Item2 + 1));
            }
        }
        return -1;
    }
    private static void NpcMultiGoals()
    {
        using (var f = new Fixture(9, 7, 0, 3))
        {
            var entry = Npc(101, P(5, 3));
            for (int y = 2; y <= 4; y++) for (int x = 4; x <= 6; x++) f.Map.Cells[x, y].Flag = true;
            f.Map.Cells[4, 2].Flag = false; f.Map.Cells[6, 4].Flag = false;
            for (int y = 0; y <= 4; y++) f.Map.Cells[3, y].Flag = true;
            var goals = new HashSet<Point> { P(4, 2), P(6, 4) };
            int best = ShortestDistance(f, f.User.CurrentLocation, goals, entry.Location);
            f.Load(entry); f.Nav.NavigateToNpc(entry); f.Plan();
            Check(f.Nav.Active && f.Nav.TargetNpcId == 101 && f.Nav.TargetLocation == entry.Location, "NPC runtime target missing");
            Check(f.Nav.Route.Count - 1 == best && goals.Contains(f.Nav.Route.Last()), "NPC did not choose globally shortest reachable adjacent cell");
            Check(!f.Nav.Route.Contains(entry.Location) && Functions.Distance(f.Nav.Route.Last(), entry.Location) == 1, "Route enters occupied NPC cell");
        }
    }
    private static void NpcAdjacent()
    {
        using (var f = new Fixture())
        {
            var entry = Npc(101, P(2, 4)); f.Block(entry.Location, 101, ObjectType.NPC); f.Load(entry); f.Nav.NavigateToNpc(entry); f.Nav.Tick();
            Check(!f.Nav.Active && f.Map.Moves.Count == 0 && f.Scene.Hints.Count == 1, "Already adjacent NPC did not finish immediately");
            Check(CEnvir.Packets.All(x => x is C.MapNpcListRequest), "NPC arrival automatically sent dialogue/action packet");
        }
    }
    private static void DirectoryEpoch()
    {
        using (var f = new Fixture())
        {
            var old = f.Request(); f.Nav.MapChanged(); var current = f.Request();
            Check(old.RequestId != current.RequestId, "Same-map epoch reused old request id");
            f.Respond(old, Npc(101, P(10, 4))); Check(!f.Nav.DirectoryAvailable && f.Nav.Npcs.Count == 0, "Same-map stale epoch accepted");
            f.Nav.DirectoryReceived(new S.MapNpcListResponse { RequestId = current.RequestId, MapIndex = 999,
                Status = MapNpcListStatus.Success, Entries = new List<MapNpcEntry> { Npc(101, P(10, 4)) } });
            Check(!f.Nav.DirectoryAvailable, "Response for other map accepted");
            f.Respond(current, Npc(102, P(11, 4))); Check(f.Nav.DirectoryAvailable && f.Nav.Npcs.Single().ObjectId == 102, "Valid response consumed by previous mismatch");
            f.Respond(current, Npc(103, P(12, 4))); Check(f.Nav.Npcs.Single().ObjectId == 102, "Duplicate response replaced snapshot");
        }
    }
    private static void DirectoryLifecycle()
    {
        using (var f = new Fixture())
        {
            var request = f.Request(); f.Nav.RefreshDirectory(true); f.Nav.RefreshDirectory(true);
            Check(CEnvir.Packets.Count == 1, "Pending directory request not deduplicated");
            f.Respond(request, null, Npc(0, P(2, 4)), Npc(101, P(-1, 0)), Npc(102, P(12, 4)), Npc(102, P(13, 4)));
            Check(f.Nav.DirectoryAvailable && f.Nav.Npcs.Count == 1 && f.Nav.Npcs[0].Location == P(12, 4), "Directory filtering/runtime dedup broken");
            f.Nav.NavigateToNpc(f.Nav.Npcs[0]); f.Plan(); f.Advance(5000); request = f.Request();
            f.Nav.DirectoryReceived(new S.MapNpcListResponse { RequestId = request.RequestId, MapIndex = request.MapIndex, Status = MapNpcListStatus.RateLimited });
            Check(f.Nav.DirectoryAvailable && f.Nav.Npcs.Count == 1 && f.Nav.Active, "Rate limit discarded valid snapshot");
            f.Advance(5000); f.Respond(f.Request()); Check(f.Nav.DirectoryAvailable && f.Nav.Npcs.Count == 0 && !f.Nav.Active, "Empty success left vanished NPC navigation alive");
        }
    }
    private static void DirectoryExpiry()
    {
        using (var f = new Fixture(100, 3, 0, 1))
        {
            var entry = Npc(101, P(95, 1)); f.Load(entry); f.Nav.NavigateToNpc(entry); f.Plan();
            for (int round = 0; round < 3; round++)
            {
                f.Advance(4000); f.Nav.Tick(); Check(f.Nav.Active, "Directory expired before fifteen seconds"); f.Ack(f.Send());
            }
            f.Advance(3000); f.Nav.Tick();
            Check(!f.Nav.Active && f.Nav.StatusText.Contains("NPC"), "Expired directory did not cancel NPC route");
            Check(CEnvir.Packets.OfType<C.MapNpcListRequest>().Count() > 1, "Active NPC route did not refresh directory");
        }
    }
    private static void NpcMovesInFlight()
    {
        using (var f = new Fixture())
        {
            var entry = Npc(101, P(12, 4)); f.Load(entry); f.Advance(5000); var request = f.Request();
            f.Nav.NavigateToNpc(entry); f.Plan(); var old = f.Send(); f.Respond(request, Npc(101, P(10, 7)));
            Check(f.Nav.Active && f.Nav.TargetLocation == P(10, 7), "Moved NPC target not reconciled");
            f.Nav.ProcessMovement(); Check(f.Map.Moves.Count == 1, "NPC move bypassed pending move gate");
            f.Ack(old); f.Plan(); Check(f.Nav.Route.First() == old.End && Functions.Distance(f.Nav.Route.Last(), P(10, 7)) == 1, "NPC new position not used after pending ACK");
        }
    }    private static void VisibleNpcIdentity()
    {
        using (var f = new Fixture())
        {
            // Same NPC configuration, distinct runtime instances. Only 101 is visible.
            var staleFirst = Npc(101, P(10, 3), 77); var second = Npc(102, P(11, 3), 77);
            var visible = f.Block(P(8, 6), 101, ObjectType.NPC);
            f.Block(P(6, 6), 102, ObjectType.Monster); // Same ObjectID alone must not override another race.
            f.Block(P(7, 6), 999, ObjectType.NPC); // An unlisted instance must not enter the interactable directory.
            f.Load(staleFirst, second);
            Check(f.Nav.Npcs.Count == 2, "Visible non-directory instance added without server approval");
            Check(f.Nav.Npcs.Single(x => x.ObjectId == 101).Location == P(8, 6), "Stale directory position not overridden during DirectoryReceived");
            Check(f.Nav.Npcs.Single(x => x.ObjectId == 102).Location == P(11, 3), "Shared configuration or wrong race changed other instance");
            Check(staleFirst.Location == P(10, 3), "Merging mutated original packet entry rather than replacing it");
            f.Nav.NavigateToNpc(staleFirst); f.Plan();
            Check(f.Nav.TargetNpcId == 101 && f.Nav.TargetLocation == P(8, 6), "Clicking stale row did not resolve current runtime instance");
            Check(!f.Nav.Route.Contains(P(8, 6)), "Route entered actual NPC cell");
            f.Map.Cells[8, 6].Objects.Remove(visible); visible.CurrentLocation = P(9, 6); f.Map.Cells[9, 6].Objects.Add(visible);
            f.Nav.Tick(); f.Plan();
            Check(f.Nav.TargetLocation == P(9, 6) && Functions.Distance(f.Nav.Route.Last(), P(9, 6)) == 1, "Tick did not replan for visible NPC move");
            Check(f.Nav.Npcs.Single(x => x.ObjectId == 102).Location == P(11, 3), "Tick mixed same-configuration NPC instances");
            // A fresh directory still has stale server coordinates; visible runtime position must win again.
            f.Advance(5000); f.Respond(f.Request(), Npc(101, P(10, 3), 77), Npc(102, P(11, 3), 77));
            Check(f.Nav.Npcs.Single(x => x.ObjectId == 101).Location == P(9, 6), "Directory refresh reverted visible runtime coordinate");
        }
    }
    private static void PortalPoints()
    {
        using (var f = new Fixture(7, 3, 0, 1))
        {
            var region = new MapRegion { Map = f.Map.MapInfo };
            region.RegionPoints.Add(P(0, 1)); region.RegionPoints.Add(P(2, 1));
            Check(region.PointList == null, "Fixture must begin before minimap initializes PointList");
            Globals.MovementInfoList.Binding.Add(new MovementInfo { SourceRegion = region });
            f.Nav.MapChanged(); Check(region.GetPointsCalls > 0, "MapChanged did not expand portal points through GetPoints");
            f.Navigate(P(6, 1));
            Check(f.Nav.Route.First() == P(0, 1) && !f.Nav.Route.Contains(P(2, 1)), "Cannot leave current portal cell or route crossed another portal");
            f.Send(); f.Nav.NavigateTo(P(2, 1)); Check(!f.Nav.Active && f.Nav.Route.Count == 0, "Coordinate portal target allowed");
            f.Map.Width = 0; f.Nav.MapChanged(); Check(region.GetPointsCalls == 1, "GetPoints called with invalid zero map width");
        }
    }
    private static void StateChanges()
    {
        Action<Fixture>[] invalidations = {
            f => f.User.Dead = true,
            f => f.User.Poison = PoisonType.WraithGrip,
            f => f.User.Buffs.Add(new StubBuff { Type = BuffType.FrostBite }),
            f => f.Scene.Observer = true,
            f => CEnvir.Connection.Disconnecting = true,
            f => CEnvir.GameUiOperationsBlocked = true
        };
        foreach (var invalidate in invalidations)
            using (var f = new Fixture()) { f.Navigate(P(12, 4)); invalidate(f); f.Nav.Tick(); Check(!f.Nav.Active, "Invalid game state did not stop route"); }
        using (var f = new Fixture())
        {
            string status = f.Nav.StatusText; f.Nav.Interrupt("inactive action"); Check(f.Nav.StatusText == status, "Inactive interrupt changed status");
            f.Navigate(P(12, 4)); f.Nav.Interrupt("manual skill"); Check(!f.Nav.Active && f.Nav.StatusText == "manual skill", "Active interrupt ignored");
            f.Navigate(P(12, 4)); f.Send(); f.Nav.MapChanged(); f.User.ServerTime = DateTime.MinValue;
            f.Navigate(P(12, 7)); f.Send(); Check(f.Map.Moves.Count == 2, "Map epoch change retained previous packet gate");
            f.Nav.Dispose(); f.Nav.Tick(); Check(!f.Nav.Active && !f.Nav.IsCurrentMap(42), "Disposed controller still active/current");
        }
    }
    private static void NpcArrivalOldRequest()
    {
        using (var f = new Fixture())
        {
            var entry = Npc(101, P(2, 4)); f.Load(entry); f.Advance(5000); var beforeArrival = f.Request();
            f.Nav.NavigateToNpc(entry); f.Nav.Tick(); f.Nav.ProcessMovement();
            Check(f.Nav.Active && f.Nav.Route.Count == 0 && f.Scene.Hints.Count == 0 && f.Map.Moves.Count == 0, "Unseen NPC snapshot alone announced arrival");
            f.Respond(beforeArrival, entry);
            Check(f.Nav.Active && f.Scene.Hints.Count == 0, "Request started before arrival incorrectly confirmed arrival");
            int count = CEnvir.Packets.Count; f.Advance(4999); f.Nav.Tick();
            Check(f.Nav.Active && CEnvir.Packets.Count == count, "Arrival confirmation bypassed five-second directory throttle");
            f.Advance(1); f.Nav.Tick(); var afterArrival = CEnvir.Packets.OfType<C.MapNpcListRequest>().Last();
            Check(afterArrival.RequestId != beforeArrival.RequestId, "Fresh post-arrival request not sent");
            f.Respond(afterArrival, entry); Check(!f.Nav.Active && f.Scene.Hints.Count == 1, "Fresh request did not confirm adjacent NPC");
        }
    }
    private static void NpcArrivalFreshRequest()
    {
        using (var f = new Fixture())
        {
            var entry = Npc(101, P(2, 4)); f.Load(entry); f.Nav.NavigateToNpc(entry); f.Nav.Tick();
            Check(f.Nav.Active && f.Nav.Route.Count == 0 && f.Scene.Hints.Count == 0, "Arrival did not enter confirmation wait");
            f.Advance(5000); f.Nav.Tick(); f.Respond(CEnvir.Packets.OfType<C.MapNpcListRequest>().Last(), entry);
            Check(!f.Nav.Active && f.Scene.Hints.Count == 1 && f.Map.Moves.Count == 0, "Post-arrival directory could not confirm");
            Check(CEnvir.Packets.All(x => x is C.MapNpcListRequest), "Arrival issued NPC dialogue packet");
        }
    }
    private static void NpcArrivalVisible()
    {
        using (var f = new Fixture())
        {
            var entry = Npc(101, P(2, 4)); f.Load(entry); f.Nav.NavigateToNpc(entry); f.Nav.Tick();
            f.Block(entry.Location, 102, ObjectType.NPC); f.Nav.Tick();
            Check(f.Nav.Active && f.Scene.Hints.Count == 0, "Different instance of same NPC configuration confirmed arrival");
            var expected = f.Block(entry.Location, 101, ObjectType.NPC); expected.Dead = true; f.Nav.Tick();
            Check(f.Nav.Active && f.Scene.Hints.Count == 0, "Dead expected NPC confirmed arrival");
            expected.Dead = false; f.Nav.Tick(); Check(!f.Nav.Active && f.Scene.Hints.Count == 1, "Live same-ID adjacent NPC did not confirm arrival");
        }
    }
    private static void NpcArrivalMoved()
    {
        using (var f = new Fixture())
        {
            var entry = Npc(101, P(2, 4)); f.Load(entry); f.Nav.NavigateToNpc(entry); f.Nav.Tick();
            f.Advance(5000); f.Nav.Tick(); f.Respond(CEnvir.Packets.OfType<C.MapNpcListRequest>().Last(), Npc(101, P(10, 6)));
            Check(f.Nav.Active && f.Nav.TargetLocation == P(10, 6) && f.Scene.Hints.Count == 0, "Moved NPC falsely confirmed arrival");
            f.Plan(); Check(f.Nav.Route.Count > 1 && Functions.Distance(f.Nav.Route.Last(), P(10, 6)) == 1, "Moved NPC did not resume route planning");
            f.Ack(f.Send()); Check(f.Nav.Active, "Moving toward changed NPC did not remain active");
        }
    }
    private static void NpcArrivalTimeout()
    {
        using (var f = new Fixture())
        {
            var entry = Npc(101, P(2, 4)); f.Load(entry); f.Nav.NavigateToNpc(entry); f.Nav.Tick();
            f.Advance(5000); f.Nav.Tick(); Check(f.Nav.Active, "Five-second movement stall incorrectly cancels arrival wait");
            f.Advance(5000); f.Nav.Tick(); Check(f.Nav.Active, "Confirmation timed out before twelve seconds");
            f.Advance(1999); f.Nav.Tick(); Check(f.Nav.Active, "Confirmation timed out at 11999 ms");
            f.Advance(1); f.Nav.Tick();
            Check(!f.Nav.Active && f.Scene.Hints.Count == 1 && f.Nav.StatusText.Contains("确认"), "Confirmation wait did not stop at twelve seconds");
        }
    }
    private static void NpcArrivalRetiredRequest()
    {
        using (var f = new Fixture())
        {
            var first = Npc(101, P(2, 4)); var next = Npc(102, P(2, 5)); f.Load(first, next);
            f.Nav.NavigateToNpc(first); f.Nav.Tick(); f.Advance(5000); f.Nav.Tick();
            var oldArrival = CEnvir.Packets.OfType<C.MapNpcListRequest>().Last();
            f.Nav.Cancel(); f.Nav.NavigateToNpc(next); f.Nav.Tick(); f.Respond(oldArrival, first, next);
            Check(f.Nav.Active && f.Nav.TargetNpcId == 102 && f.Scene.Hints.Count == 0, "Retired arrival request confirmed replacement without fresh request");
            f.Advance(5000); f.Nav.Tick(); var fresh = CEnvir.Packets.OfType<C.MapNpcListRequest>().Last();
            Check(fresh.RequestId != oldArrival.RequestId, "Replacement arrival did not issue own confirmation request");
            f.Respond(fresh, first, next); Check(!f.Nav.Active && f.Scene.Hints.Count == 1, "Replacement fresh confirmation failed");
        }
    }
    private static void ReplacementTimeout()
    {
        using (var f = new Fixture())
        {
            f.Navigate(P(12, 4)); f.Send(); f.Advance(1000); f.Nav.NavigateTo(P(12, 7));
            f.Advance(3999); f.Nav.Tick(); Check(f.Nav.Active && f.Nav.Route.Count == 0 && f.Map.Moves.Count == 1, "Retired packet gate released before timeout");
            f.Advance(1); f.Nav.Tick(); f.Plan();
            Check(f.Nav.Active && f.Nav.Route.Count > 1, "Retired packet timeout cancelled waiting replacement"); f.Send();
        }
    }
    private static void CancelledTimeoutWithoutTick()
    {
        using (var f = new Fixture())
        {
            f.Navigate(P(12, 4)); f.Send(); f.Nav.Cancel(); f.Advance(5001);
            f.Nav.NavigateTo(P(12, 7)); f.Plan();
            Check(f.Nav.Active && f.Nav.Route.Count > 1, "Expired retired gate needs an idle Tick before accepting replacement"); f.Send();
        }
    }}