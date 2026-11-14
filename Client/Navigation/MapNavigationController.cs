using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Client.Envir;
using Client.Models;
using Client.Models.Automation;
using Client.Scenes;
using Library;
using Library.Network;
using C = Library.Network.ClientPackets;
using S = Library.Network.ServerPackets;

namespace Client.Navigation
{
    /// <summary>Owns one same-map route. Only an acknowledged C.Move advances the route.</summary>
    public sealed class MapNavigationController : IDisposable
    {
        private readonly GameScene scene;
        private readonly AutomaticActionExecutor executor;
        private NavigationMoveGate moves => executor.Moves;
        public ActionContext Context => executor.Coordinator.Context();
        private readonly HashSet<Point> portals = new HashSet<Point>();
        private readonly HashSet<Point> npcCells = new HashSet<Point>();
        private readonly Queue<DateTime> replans = new Queue<DateTime>();
        private IReadOnlyList<Point> path = new Point[0];
        private NavigationSearch search;
        private int cursor;
        private int pendingCursor;
        private long navigationId;
        public long MapEpoch => executor.Coordinator.MapEpoch;
        private long mapEpoch => MapEpoch;
        private DateTime waitUntil, lastProgress, nextDirectory, requestTime, directoryReceivedAt;
        private int requestId, pendingRequestId;
        private long requestEpoch;
        private bool sending, disposed;
        private bool awaitingNpcConfirmation, pendingRequestForArrival;
        private DateTime arrivalConfirmationStarted;
        private uint? targetNpcId;
        private Point? target;
        private Point confirmedStart;
        private List<MapNpcEntry> npcs = new List<MapNpcEntry>();

        public bool Active { get; private set; }
        public string StatusText { get; private set; } = "左键点击地图或 NPC 开始寻路";
        public IReadOnlyList<Point> Route => new RouteSlice(path, cursor);
        public Point? TargetLocation => target;
        public uint? TargetNpcId => targetNpcId;
        public IReadOnlyList<MapNpcEntry> Npcs => npcs;
        public bool DirectoryAvailable { get; private set; }
        public string DirectoryStatus { get; private set; } = "尚未加载 NPC 名单";
        public int MapIndex => scene.MapControl?.MapInfo?.Index ?? -1;
        public event Action Changed;
        public int LastExpandedNodes { get; private set; }
        public double LastSearchMilliseconds { get; private set; }

        public MapNavigationController(GameScene scene, AutomaticActionExecutor executor = null)
        {
            this.scene = scene ?? throw new ArgumentNullException(nameof(scene));
            this.executor = executor ?? new AutomaticActionExecutor();
        }

        public bool IsCurrentMap(int mapIndex) => !disposed && MapIndex == mapIndex;

        public void MapChanged()
        {
            Cancel();
            executor.MapChanged();
            pendingRequestId = 0;
            DirectoryAvailable = false;
            DirectoryStatus = "尚未加载 NPC 名单";
            npcs = new List<MapNpcEntry>();
            npcCells.Clear();
            portals.Clear();
            foreach (var movement in Globals.MovementInfoList.Binding)
            {
                if (movement.SourceRegion?.Map != scene.MapControl.MapInfo || scene.MapControl.Width <= 0) continue;
                foreach (Point point in movement.SourceRegion.GetPoints(scene.MapControl.Width)) portals.Add(point);
            }
            nextDirectory = DateTime.MinValue;
            Changed?.Invoke();
        }

        private bool Ready => !disposed && !scene.Observer && scene.User != null && !scene.User.Dead &&
            scene.MapControl?.MapInfo != null && scene.MapControl.Cells != null &&
            scene.MapControl.Width > 0 && scene.MapControl.Height > 0 &&
            CEnvir.Connection != null && !CEnvir.Connection.Disconnecting && !CEnvir.GameUiOperationsBlocked;

        public void NavigateTo(Point point)
        {
            Begin(point, null);
        }

        public void NavigateToNpc(MapNpcEntry npc)
        {
            // Resolve by runtime identity so a stale row cannot route to a previous spawn.
            MapNpcEntry live = npc == null ? null : npcs.FirstOrDefault(x => x.ObjectId == npc.ObjectId);
            if (live == null) { Cancel(); Finish("NPC 已失效，请刷新名单"); return; }
            Begin(live.Location, live.ObjectId);
        }

        private void Begin(Point point, uint? npcId)
        {
            Cancel();
            scene.AutoRun = false;
            if (!Ready) { SetStatus("当前无法寻路"); return; }
            scene.MapControl.MapButtons = System.Windows.Forms.MouseButtons.None;
            scene.MapControl.Mining = false;
            scene.User.MagicAction = null;
            MapObject.TargetObject = null;
            MapObject.MagicObject = null;
            target = point;
            targetNpcId = npcId;
            if (!npcId.HasValue && !CanEnter(point, false))
            {
                Finish(portals.Contains(point) ? "目标是传送区域，请选择其他位置" : "目标位置不可通行");
                return;
            }
            executor.Coordinator.Claim(ActionOrigin.Navigation);
            Active = true;
            lastProgress = CEnvir.Now;
            replans.Clear();
            waitUntil = DateTime.MinValue;
            SetStatus(moves.Pending ? "等待上一段移动确认" : "正在计算路线…");
            if (!moves.Pending) BeginSearch();
        }

        public void Interrupt(string reason)
        {
            if (Active) Cancel(reason);
        }

        public void ActionIntent()
        {
            if (!sending && Active) Cancel("手动动作，寻路已停止");
        }

        public void Cancel(string reason = null)
        {
            navigationId++;
            replanAfterMove = false;
            awaitingNpcConfirmation = false;
            // A request from an earlier route may refresh the list, but cannot confirm a replacement's arrival.
            pendingRequestForArrival = false;
            bool wasActive = Active;
            Active = false;
            executor.Coordinator.Release(ActionOrigin.Navigation);
            search = null;
            path = new Point[0];
            cursor = 0;
            target = null;
            targetNpcId = null;
            // Keep a packet already sent: a new route must wait for its result too.
            if (reason != null) StatusText = reason;
            else if (wasActive) StatusText = "寻路已停止";
            if (wasActive || reason != null) Changed?.Invoke();
        }

        private void SetStatus(string message)
        {
            StatusText = message;
            Changed?.Invoke();
        }

        private void Finish(string message)
        {
            Cancel(message);
            scene.ReceiveChat(message, MessageType.Hint);
        }

        private bool InBounds(Point p) => p.X >= 0 && p.Y >= 0 && p.X < scene.MapControl.Width && p.Y < scene.MapControl.Height;

        public NavigationGrid CreateGrid(Func<Point, bool> constraint = null)
        {
            var terrain = scene.MapControl.Cells;
            var occupied = new HashSet<Point>(scene.MapControl.Objects.Where(x => x != scene.User && x.Blocking).Select(x => x.CurrentLocation));
            occupied.UnionWith(npcCells);
            return new NavigationGrid(scene.MapControl.Width, scene.MapControl.Height,
                p => terrain[p.X, p.Y] != null && !terrain[p.X, p.Y].Flag,
                new HashSet<Point>(portals), occupied, constraint);
        }

        public bool CanCombatEnter(Point p) => CanEnter(p, true);

        private bool CanEnter(Point p, bool dynamic)
        {
            if (!InBounds(p) || portals.Contains(p) || scene.MapControl.Cells[p.X, p.Y] == null ||
                scene.MapControl.Cells[p.X, p.Y].Flag || npcCells.Contains(p)) return false;
            if (!dynamic) return true;
            var objects = scene.MapControl.Cells[p.X, p.Y].Objects;
            return objects == null || !objects.Any(x => x != scene.User && x.Blocking);
        }

        private void BeginSearch()
        {
            if (!Active || moves.Pending || !Ready) return;
            var goals = new List<Point>();
            if (targetNpcId.HasValue)
            {
                MapNpcEntry npc = npcs.FirstOrDefault(x => x.ObjectId == targetNpcId.Value);
                if (npc == null) { Finish("NPC 已离开当前地图"); return; }
                target = npc.Location;
                for (int y = -1; y <= 1; y++)
                    for (int x = -1; x <= 1; x++)
                    {
                        if (x == 0 && y == 0) continue;
                        Point p = new Point(npc.Location.X + x, npc.Location.Y + y);
                        if (CanEnter(p, true) || (p == scene.User.CurrentLocation && !portals.Contains(p))) goals.Add(p);
                    }
            }
            else if (target.HasValue && CanEnter(target.Value, false)) goals.Add(target.Value);
            if (goals.Count == 0) { Finish("目标附近没有可达位置"); return; }
            confirmedStart = scene.User.CurrentLocation;
            // Snapshot visible dynamic occupancy for a consistent incremental search. Terrain is immutable for this map epoch.
            var grid = CreateGrid();
            search = new NavigationSearch(confirmedStart, goals, grid.Width, grid.Height, grid.CanEnter);
            SetStatus("正在计算路线…");
        }

        /// <summary>Runs before automatic skills; movement itself follows the existing map input clock.</summary>
        public void Tick()
        {
            if (disposed) return;
            // A cancelled route still owns its in-flight packet until ACK or timeout.
            // Expiring that packet must release the gate without stopping its replacement.
            if (moves.Pending && moves.TimedOut(CEnvir.Now))
            {
                executor.MoveCompleted(ActionFeedbackKind.Timeout);
                bool currentRoute = Active && moves.NavigationId == navigationId && moves.MapEpoch == mapEpoch;
                moves.Reset();
                if (currentRoute) { Finish("移动确认超时，寻路已停止"); return; }
            }
            if (Active && (!Ready || (scene.User.Poison & (PoisonType.Paralysis | PoisonType.WraithGrip)) != 0 ||
                scene.User.Buffs.Any(x => x.Type == BuffType.DragonRepulse || x.Type == BuffType.FrostBite)))
                Cancel("状态变化，寻路已停止");
            if (scene.BigMapBox?.IsVisible == true || (Active && targetNpcId.HasValue))
            {
                if (MergeVisibleNpcLocations())
                {
                    RebuildNpcCells();
                    ReconcileNpcTarget();
                    Changed?.Invoke();
                }
                RefreshDirectory();
            }
            if (Active && targetNpcId.HasValue && CEnvir.Now - directoryReceivedAt >= TimeSpan.FromSeconds(15))
                Finish("NPC 名单已过期，寻路已停止");
            if (!Active) return;
            if (awaitingNpcConfirmation)
            {
                var visible = scene.MapControl.Objects.FirstOrDefault(x => x.Race == ObjectType.NPC &&
                    x.ObjectID == targetNpcId && !x.Dead);
                if (visible != null && IsNpcAdjacent(visible.CurrentLocation)) { Arrive(); return; }
                if (CEnvir.Now - arrivalConfirmationStarted >= TimeSpan.FromSeconds(12))
                    Finish("无法确认 NPC 当前位置，寻路已停止");
                return;
            }
            if (moves.Pending) return;
            if (search == null && path.Count > 0 && CEnvir.Now - lastProgress >= TimeSpan.FromSeconds(5))
            { Finish("长时间未能移动，寻路已停止"); return; }
            if (CEnvir.Now < waitUntil || CEnvir.Now < scene.User.ServerTime) return;
            if (search == null && path.Count == 0) BeginSearch();
            if (search == null || !search.Step()) return;
            LastExpandedNodes = search.ExpandedNodes;
            LastSearchMilliseconds = search.ElapsedMilliseconds;
            if (search.Status != NavigationSearchStatus.Found)
            {
                Finish(search.Status == NavigationSearchStatus.BudgetExceeded ? "路线计算超时，请选择较近的位置" : "无法到达目标位置");
                return;
            }
            path = search.Path;
            cursor = 0;
            search = null;
            if (path.Count == 1) { Arrive(); return; }
            SetStatus(targetNpcId.HasValue ? "正在前往 NPC…" : "正在前往目标位置…");
        }

        public void ProcessMovement()
        {
            if (!Active || !Ready || executor.Pending || search != null || path.Count == 0 ||
                CEnvir.Now < waitUntil || !scene.MoveFrame) return;
            if (scene.User.CurrentLocation != path[cursor]) { Cancel("位置变化，寻路已停止"); return; }
            if (cursor + 1 >= path.Count) { Arrive(); return; }
            int max = scene.MapControl.NavigationStepLimit;
            MirDirection direction = Functions.DirectionFromPoint(path[cursor], path[cursor + 1]);
            int distance = 0;
            for (int i = 1; i <= max && cursor + i < path.Count; i++)
            {
                Point p = path[cursor + i];
                if (Functions.DirectionFromPoint(path[cursor + i - 1], p) != direction) break;
                if (!CanEnter(p, true)) break;
                distance++;
            }
            if (distance == 0) { Retry("前方暂时被阻挡"); return; }
            pendingCursor = cursor + distance;
            confirmedStart = scene.User.CurrentLocation;
            sending = true;
            try { scene.MapControl.TryNavigationMove(direction, distance); }
            finally { sending = false; }
        }

        // Called only after C.Move was actually enqueued, never on a rejected AttemptAction.
        public void MoveSent(Point end, MirDirection direction, int distance, ActionContext context = null)
        {
            long route = context?.Origin == ActionOrigin.Combat ? -context.Session - 2 : sending && Active ? navigationId : -1;
            if (moves.TryBegin(route, mapEpoch,
                sending ? confirmedStart : Functions.Move(end, Functions.ShiftDirection(direction, 4), distance),
                end, (int)direction, distance, CEnvir.Now)) executor.MoveSent(context ?? Context);
        }

        public void MoveAcknowledged(Point location, MirDirection direction, int distance)
        {
            var result = moves.Complete(location, (int)direction, distance, navigationId, mapEpoch);
            executor.MoveCompleted(result == MoveAcknowledgement.Mismatch || result == MoveAcknowledgement.None ? ActionFeedbackKind.Mismatch : ActionFeedbackKind.Confirmed);
            if (!Active) return;
            if (result == MoveAcknowledgement.Mismatch || result == MoveAcknowledgement.None)
            { Cancel("移动位置变化，寻路已停止"); return; }
            if (result == MoveAcknowledgement.RetiredRoute)
            {
                search = null;
                path = new Point[0];
                return;
            }
            if (replanAfterMove)
            {
                replanAfterMove = false;
                path = new Point[0];
                cursor = 0;
                return;
            }
            if (path.Count == 0 || pendingCursor >= path.Count) { Cancel("路线已失效"); return; }
            cursor = pendingCursor;
            lastProgress = CEnvir.Now;
            if (cursor + 1 >= path.Count) Arrive();
            else Changed?.Invoke();
        }

        // A matching refusal of the retired route still releases the gate for its replacement.
        // The caller applies the authoritative location before the next search slice.
        public bool MoveRejected(Point location)
        {
            bool retiredRefusal = moves.Pending && moves.MapEpoch == mapEpoch &&
                moves.NavigationId != navigationId && moves.Start == location;
            bool combatRefusal = moves.Pending && moves.Start == location && executor.Coordinator.Owner == ActionOrigin.Combat;
            bool retry = moves.Reject(location, navigationId, mapEpoch);
            executor.MoveCompleted(retry || retiredRefusal || combatRefusal ? ActionFeedbackKind.Rejected : ActionFeedbackKind.Mismatch);
            executor.Reject();
            if (!Active) return combatRefusal;
            if (retry || retiredRefusal) Retry("移动被拒绝，正在重新寻路");
            else Cancel("位置变化，寻路已停止");
            return retry || retiredRefusal;
        }

        private void Retry(string message)
        {
            if (!Active) return;
            DateTime now = CEnvir.Now;
            while (replans.Count > 0 && now - replans.Peek() > TimeSpan.FromSeconds(5)) replans.Dequeue();
            if (replans.Count >= 3 || now - lastProgress >= TimeSpan.FromSeconds(5))
            { Finish("道路持续受阻，寻路已停止"); return; }
            replans.Enqueue(now);
            search = null;
            path = new Point[0];
            cursor = 0;
            waitUntil = now.AddMilliseconds(300);
            SetStatus(message);
        }

        private bool IsNpcAdjacent(Point npcLocation)
        {
            int distance = Math.Max(Math.Abs(scene.User.CurrentLocation.X - npcLocation.X),
                Math.Abs(scene.User.CurrentLocation.Y - npcLocation.Y));
            return distance == 1;
        }

        private void Arrive(bool directoryConfirmed = false)
        {
            if (targetNpcId.HasValue && !directoryConfirmed)
            {
                var visible = scene.MapControl.Objects.FirstOrDefault(x => x.Race == ObjectType.NPC &&
                    x.ObjectID == targetNpcId.Value && !x.Dead);
                if (visible == null)
                {
                    if (!awaitingNpcConfirmation) arrivalConfirmationStarted = CEnvir.Now;
                    awaitingNpcConfirmation = true;
                    search = null;
                    path = new Point[0];
                    cursor = 0;
                    SetStatus("正在确认 NPC 当前位置…");
                    // Keep the normal request throttle. Only a request begun after arrival may confirm it.
                    RefreshDirectory(true);
                    return;
                }
                if (!IsNpcAdjacent(visible.CurrentLocation))
                {
                    MergeVisibleNpcLocations();
                    RebuildNpcCells();
                    ReconcileNpcTarget();
                    search = null;
                    path = new Point[0];
                    cursor = 0;
                    return;
                }
            }
            Finish(targetNpcId.HasValue ? "已到达 NPC 附近，请点击 NPC 对话" : "已到达目标位置");
        }

        public void RefreshDirectory(bool force = false)
        {
            if (!Ready) return;
            DateTime now = CEnvir.Now;
            if (pendingRequestId != 0)
            {
                if (now - requestTime < TimeSpan.FromSeconds(5)) return;
                pendingRequestId = 0;
                DirectoryStatus = "NPC 名单请求超时";
                Changed?.Invoke();
            }
            if (now < nextDirectory) return;
            nextDirectory = now.AddSeconds(5);
            pendingRequestId = ++requestId;
            if (pendingRequestId <= 0) pendingRequestId = requestId = 1;
            requestEpoch = mapEpoch;
            requestTime = now;
            pendingRequestForArrival = awaitingNpcConfirmation;
            if (!DirectoryAvailable) DirectoryStatus = "正在加载 NPC 名单…";
            CEnvir.Enqueue(new C.MapNpcListRequest { RequestId = pendingRequestId, MapIndex = MapIndex });
            Changed?.Invoke();
        }

        public void DirectoryReceived(S.MapNpcListResponse response)
        {
            if (disposed || pendingRequestId == 0 || response.RequestId != pendingRequestId ||
                requestEpoch != mapEpoch || !IsCurrentMap(response.MapIndex)) return;
            bool confirmsArrival = pendingRequestForArrival;
            pendingRequestId = 0;
            pendingRequestForArrival = false;
            if (response.Status != MapNpcListStatus.Success)
            {
                DirectoryStatus = response.Status == MapNpcListStatus.RateLimited ? "NPC 名单刷新过快，稍后重试" : "当前无法获取 NPC 名单";
                if (response.Status != MapNpcListStatus.RateLimited)
                {
                    DirectoryAvailable = false;
                    npcs.Clear();
                    npcCells.Clear();
                    if (Active && targetNpcId.HasValue) Cancel("NPC 名单失效，寻路已停止");
                }
                Changed?.Invoke();
                return;
            }
            npcs = (response.Entries ?? new List<MapNpcEntry>()).Where(x => x != null && x.ObjectId != 0 && InBounds(x.Location))
                .GroupBy(x => x.ObjectId).Select(x => x.First()).OrderBy(x => x.Name, StringComparer.CurrentCulture).ThenBy(x => x.ObjectId).ToList();
            MergeVisibleNpcLocations();
            RebuildNpcCells();
            directoryReceivedAt = CEnvir.Now;
            DirectoryAvailable = true;
            DirectoryStatus = npcs.Count == 0 ? "当前地图没有可交互 NPC" : $"当前地图 {npcs.Count} 个 NPC";
            ReconcileNpcTarget();
            if (Active && awaitingNpcConfirmation && confirmsArrival)
            {
                awaitingNpcConfirmation = false;
                if (target.HasValue && IsNpcAdjacent(target.Value)) Arrive(true);
            }
            Changed?.Invoke();
        }

        private bool MergeVisibleNpcLocations()
        {
            bool changed = false;
            foreach (var visible in scene.MapControl.Objects)
            {
                if (visible.Race != ObjectType.NPC || !InBounds(visible.CurrentLocation)) continue;
                int index = npcs.FindIndex(x => x.ObjectId == visible.ObjectID);
                if (index < 0 || npcs[index].Location == visible.CurrentLocation) continue;
                if (!changed) npcs = new List<MapNpcEntry>(npcs);
                var old = npcs[index];
                npcs[index] = new MapNpcEntry { ObjectId = old.ObjectId, NpcIndex = old.NpcIndex,
                    Name = old.Name, Location = visible.CurrentLocation };
                changed = true;
            }
            return changed;
        }

        private void RebuildNpcCells()
        {
            npcCells.Clear();
            foreach (var npc in npcs) npcCells.Add(npc.Location);
        }

        private void ReconcileNpcTarget()
        {
            if (!Active || !targetNpcId.HasValue) return;
            var live = npcs.FirstOrDefault(x => x.ObjectId == targetNpcId.Value);
            if (live == null) Cancel("NPC 已离开当前地图");
            else if (target != live.Location)
            {
                target = live.Location;
                awaitingNpcConfirmation = false;
                search = null;
                if (!moves.Pending) { path = new Point[0]; cursor = 0; }
                else replanAfterMove = true;
            }
        }

        private bool replanAfterMove;

        public void Dispose()
        {
            Cancel();
            disposed = true;
            moves.Reset();
            Changed = null;
            npcs.Clear();
            portals.Clear();
            npcCells.Clear();
        }

        private sealed class RouteSlice : IReadOnlyList<Point>
        {
            private readonly IReadOnlyList<Point> source;
            private readonly int start;
            public RouteSlice(IReadOnlyList<Point> source, int start) { this.source = source; this.start = start; }
            public int Count => Math.Max(0, source.Count - start);
            public Point this[int index] => source[index + start];
            public IEnumerator<Point> GetEnumerator() { for (int i = start; i < source.Count; i++) yield return source[i]; }
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }
    }
}
