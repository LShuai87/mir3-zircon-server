using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using Client.Navigation;

namespace Client.Models.Combat
{
    public sealed class CombatTargetSnapshot
    {
        public uint Id { get; set; }
        public Point Location { get; set; }
        public bool Visible { get; set; }
        public bool Dead { get; set; }
        public bool Pet { get; set; }
        public bool Companion { get; set; }
        public bool Boss { get; set; }
        public int AI { get; set; }
        public int MapIndex { get; set; }
    }

    /// <summary>Only known visible objects. A budget limit is never evidence of no path or no monsters.</summary>
    public sealed class AutoCombatTargetSelector
    {
        private readonly Dictionary<uint, DateTime> unreachable = new Dictionary<uint, DateTime>();
        private readonly HashSet<uint> assessed = new HashSet<uint>(), reachable = new HashSet<uint>();
        private readonly Dictionary<uint, DateTime> deferred = new Dictionary<uint, DateTime>();
        private List<CombatTargetSnapshot> candidates = new List<CombatTargetSnapshot>();
        private NavigationSearch search;
        private CombatTargetSnapshot evaluating;
        private int cursor, batchCount, batchNodes;
        private double batchMs;
        private CombatTargetSnapshot best;
        private IReadOnlyList<Point> bestPath;
        private int bestCost;
        private Point searchStart;
        public CombatTargetSnapshot Target { get; private set; }
        public IReadOnlyList<Point> Path { get; private set; } = new Point[0];
        public int KnownEligibleCount => candidates.Count;
        public int UnevaluatedCount => candidates.Count(x => !assessed.Contains(x.Id));
        public int ReachableCount => candidates.Count(x => reachable.Contains(x.Id));
        public int UnreachableCount(DateTime now) => candidates.Count(x => unreachable.ContainsKey(x.Id) && now < unreachable[x.Id]);
        public int DeferredCount(DateTime now) => candidates.Count(x => deferred.ContainsKey(x.Id) && now < deferred[x.Id]);
        public int LastExpandedNodes { get; private set; }
        public double LastSearchMilliseconds { get; private set; }
        public static bool Eligible(CombatTargetSnapshot target, int map, Point center, AutoCombatSettings settings) =>
            target != null && target.Id != 0 && target.MapIndex == map && target.Visible && !target.Dead &&
            !target.Pet && !target.Companion && target.AI >= 0 && (!settings.SkipBosses || !target.Boss) &&
            NavigationGrid.Distance(center, target.Location) <= settings.Radius;
        public void Update(IEnumerable<CombatTargetSnapshot> objects, int map, Point center, Point user, AutoCombatSettings settings)
        {
            var previous = candidates.Count == 0 ? 0 : candidates[cursor % candidates.Count].Id;
            candidates = objects.Where(x => Eligible(x, map, center, settings))
                .OrderBy(x => NavigationGrid.Distance(x.Location, user)).ThenBy(x => x.Id).ToList();
            int index = candidates.FindIndex(x => x.Id == previous);
            cursor = index < 0 ? 0 : index;
            if (evaluating != null && !candidates.Any(x => x.Id == evaluating.Id && x.Location == evaluating.Location))
            { search = null; evaluating = null; }
            var ids = new HashSet<uint>(candidates.Select(x => x.Id));
            assessed.IntersectWith(ids); reachable.IntersectWith(ids);
            foreach (uint id in unreachable.Keys.Where(x => !ids.Contains(x)).ToArray()) unreachable.Remove(id);
            foreach (uint id in deferred.Keys.Where(x => !ids.Contains(x)).ToArray()) deferred.Remove(id);
        }
        public void Reset()
        {
            candidates.Clear(); unreachable.Clear(); deferred.Clear(); assessed.Clear(); reachable.Clear(); cursor = 0;
            search = null; evaluating = null; Target = null; Path = new Point[0]; ResetBatch();
        }
        private void ResetBatch() { batchCount = batchNodes = 0; batchMs = 0; best = null; bestPath = null; bestCost = int.MaxValue; }
        private TargetSearchResult FinishBatch()
        {
            bool found = best != null;
            if (found) { Target = best; Path = bestPath; }
            ResetBatch();
            return found ? TargetSearchResult.TargetFound : TargetSearchResult.Searching;
        }
        private static int Cost(IReadOnlyList<Point> path)
        {
            int cost = 0;
            for (int i = 1; i < path.Count; i++)
                cost += path[i].X != path[i - 1].X && path[i].Y != path[i - 1].Y ? 14 : 10;
            return cost;
        }
        public void Skip(uint id, DateTime now, bool budget = false)
        {
            assessed.Add(id); reachable.Remove(id);
            if (budget) deferred[id] = now.AddMilliseconds(AutoCombatTiming.BudgetBackoffMs);
            else unreachable[id] = now.AddMilliseconds(AutoCombatTiming.UnreachableMs);
            search = null; evaluating = null; Target = null; Path = new Point[0];
        }
        public static IEnumerable<Point> Goals(Point target, Point start, NavigationGrid grid, int minimum, int maximum)
        {
            for (int y = -maximum; y <= maximum; y++)
                for (int x = -maximum; x <= maximum; x++)
                {
                    int distance = Math.Max(Math.Abs(x), Math.Abs(y));
                    if (distance < minimum || distance > maximum || distance == 0) continue;
                    var point = new Point(target.X + x, target.Y + y);
                    if (grid.CanEnter(point) || (point == start && grid.InBounds(point))) yield return point;
                }
        }
        public TargetSearchResult Step(DateTime now, Point user, NavigationGrid grid, int minimum, int maximum, int legalCastRange = 0)
        {
            Target = null;
            if ((search != null || best != null) && searchStart != user) { search = null; evaluating = null; ResetBatch(); }
            if (best != null && !candidates.Any(x => x.Id == best.Id && x.Location == best.Location)) { best = null; bestPath = null; bestCost = int.MaxValue; }
            if (candidates.Count == 0) { search = null; evaluating = null; return TargetSearchResult.NoEligibleKnownTarget; }
            var frame = Stopwatch.StartNew();
            int visited = 0;
            bool budgetDeferred = false;
            while (frame.Elapsed.TotalMilliseconds < 2 && visited < candidates.Count)
            {
                if (search == null)
                {
                    if (batchCount >= 3 || batchNodes >= 4096 || batchMs >= 50) return FinishBatch();
                    evaluating = candidates[cursor % candidates.Count];
                    cursor = (cursor + 1) % candidates.Count; visited++;
                    DateTime until;
                    if (unreachable.TryGetValue(evaluating.Id, out until) && now < until) { evaluating = null; continue; }
                    if (deferred.TryGetValue(evaluating.Id, out until) && now < until) { budgetDeferred = true; evaluating = null; continue; }
                    if (legalCastRange > 0 && NavigationGrid.Distance(user, evaluating.Location) <= legalCastRange)
                    {
                        assessed.Add(evaluating.Id); reachable.Add(evaluating.Id);
                        Target = evaluating; Path = new[] { user }; evaluating = null; ResetBatch();
                        return TargetSearchResult.TargetFound;
                    }
                    searchStart = user;
                    search = new NavigationSearch(user, Goals(evaluating.Location, user, grid, minimum, maximum), grid.Width, grid.Height, grid.CanEnter)
                    { MaxExpandedNodes = Math.Max(0, 4096 - batchNodes), MaxElapsedMilliseconds = Math.Max(0, 50 - batchMs) };
                    batchCount++;
                }
                int before = search.ExpandedNodes; double beforeMs = search.ElapsedMilliseconds;
                search.Step(Math.Max(0, 2 - frame.Elapsed.TotalMilliseconds));
                batchNodes += search.ExpandedNodes - before; batchMs += search.ElapsedMilliseconds - beforeMs;
                LastExpandedNodes = batchNodes; LastSearchMilliseconds = batchMs;
                if (search.Status == NavigationSearchStatus.Searching) return TargetSearchResult.Searching;
                if (search.Status == NavigationSearchStatus.Found)
                {
                    assessed.Add(evaluating.Id); reachable.Add(evaluating.Id);
                    int cost = Cost(search.Path);
                    if (best == null || cost < bestCost || (cost == bestCost && evaluating.Id < best.Id))
                    { best = evaluating; bestPath = search.Path; bestCost = cost; }
                    search = null; evaluating = null;
                    continue;
                }
                bool budget = search.Status == NavigationSearchStatus.BudgetExceeded;
                Skip(evaluating.Id, now, budget); budgetDeferred |= budget;
            }
            if (best != null && (visited >= candidates.Count || batchCount >= 3)) return FinishBatch();
            if (candidates.All(x => unreachable.ContainsKey(x.Id) && now < unreachable[x.Id]))
            { ResetBatch(); return TargetSearchResult.TemporarilyUnreachable; }
            if (candidates.All(x => (unreachable.ContainsKey(x.Id) && now < unreachable[x.Id]) ||
                (deferred.ContainsKey(x.Id) && now < deferred[x.Id]))) { ResetBatch(); return TargetSearchResult.BudgetDeferred; }
            return budgetDeferred ? TargetSearchResult.BudgetDeferred : TargetSearchResult.Searching;
        }
    }
}
