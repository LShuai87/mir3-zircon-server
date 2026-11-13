using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using Client.Navigation;

internal static class NavigationSearchTests
{
    private static int checks;

    private static int Main()
    {
        try
        {
            UWall();
            DiagonalCorners();
            UnreachableAndBounds();
            MultiGoal();
            IncrementalBudgets();
            InputValidation();
            SparseLargeCoordinates();
            RandomizedShortestPaths();
            Console.WriteLine("NavigationSearch: PASS ({0} checks; 160 randomized BFS comparisons).", checks);
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static void Check(bool condition, string message)
    {
        checks++;
        if (!condition) throw new InvalidOperationException(message);
    }

    private static NavigationSearch Solve(Point start, Point[] goals, int width, int height, Func<Point, bool> canEnter)
    {
        var search = new NavigationSearch(start, goals, width, height, canEnter);
        for (int count = 0; !search.Step(); count++)
            if (count > 100000) throw new InvalidOperationException("Search did not terminate.");
        if (search.Status == NavigationSearchStatus.Found)
        {
            Check(search.Path.Count > 0 && search.Path[0] == start, "Path must include start.");
            Check(Array.IndexOf(goals, search.Path[search.Path.Count - 1]) >= 0, "Path must include a requested goal.");
            for (int index = 1; index < search.Path.Count; index++)
            {
                Point previous = search.Path[index - 1], point = search.Path[index];
                Check(point.X >= 0 && point.Y >= 0 && point.X < width && point.Y < height, "Path left map bounds.");
                Check(canEnter(point), "Path entered a blocked cell.");
                Check(Math.Max(Math.Abs(point.X - previous.X), Math.Abs(point.Y - previous.Y)) == 1, "Path skipped a cell.");
            }
        }
        else Check(search.Path.Count == 0, "Failed search exposed a partial route.");
        return search;
    }

    private static void UWall()
    {
        var blocked = new HashSet<Point>();
        for (int y = 1; y <= 5; y++) { blocked.Add(new Point(2, y)); blocked.Add(new Point(6, y)); }
        for (int x = 2; x <= 6; x++) blocked.Add(new Point(x, 5));
        Point start = new Point(4, 4);
        var goals = new[] { new Point(4, 7) };
        Func<Point, bool> passable = p => !blocked.Contains(p);
        var search = Solve(start, goals, 9, 9, passable);
        Check(search.Status == NavigationSearchStatus.Found, "U wall must be navigable through its mouth.");
        Check(search.Path.Count - 1 == BreadthFirstDistance(start, goals, 9, 9, passable), "U-wall route is not shortest.");
        bool leftMouth = false;
        foreach (Point point in search.Path) if (point.Y == 0) leftMouth = true;
        Check(leftMouth, "U wall was crossed instead of exited through its mouth.");
    }

    private static void DiagonalCorners()
    {
        Func<Point, bool> passable = p => p == new Point(0, 0) || p == new Point(1, 1);
        var search = Solve(Point.Empty, new[] { new Point(1, 1) }, 2, 2, passable);
        Check(search.Status == NavigationSearchStatus.Found && search.Path.Count == 2, "Diagonal must not invent side-cell blocking.");
        var leaveBlockedStart = Solve(Point.Empty, new[] { new Point(1, 1) }, 2, 2, p => p == new Point(1, 1));
        Check(leaveBlockedStart.Status == NavigationSearchStatus.Found, "Player must be allowed to leave an occupied start.");
        var arrived = Solve(Point.Empty, new[] { Point.Empty }, 1, 1, p => false);
        Check(arrived.Status == NavigationSearchStatus.Found && arrived.Path.Count == 1 && arrived.ExpandedNodes == 0, "Same-cell arrival must be immediate.");
    }

    private static void UnreachableAndBounds()
    {
        Func<Point, bool> checkedPassable = p =>
        {
            Check(p.X >= 0 && p.Y >= 0 && p.X < 4 && p.Y < 4, "Predicate received an out-of-bounds coordinate.");
            return p.X != 2;
        };
        var unreachable = Solve(Point.Empty, new[] { new Point(3, 3) }, 4, 4, checkedPassable);
        Check(unreachable.Status == NavigationSearchStatus.NoPath, "Solid divider must be unreachable.");
        var blockedGoal = Solve(Point.Empty, new[] { new Point(2, 2) }, 4, 4, checkedPassable);
        Check(blockedGoal.Status == NavigationSearchStatus.NoPath, "Blocked goal must be unreachable.");
        Func<Point, bool> mustNotCall = p => { throw new InvalidOperationException("Invalid bounds called predicate."); };
        var badStart = Solve(new Point(-1, 0), new[] { new Point(1, 1) }, 4, 4, mustNotCall);
        Check(badStart.Status == NavigationSearchStatus.NoPath, "Negative start was accepted.");
        Check(Solve(new Point(4, 0), new[] { Point.Empty }, 4, 4, mustNotCall).Status == NavigationSearchStatus.NoPath, "Width boundary was accepted.");
        Check(Solve(new Point(0, 4), new[] { Point.Empty }, 4, 4, mustNotCall).Status == NavigationSearchStatus.NoPath, "Height boundary was accepted.");
        Check(Solve(Point.Empty, new[] { new Point(-1, 0), new Point(4, 0), new Point(0, 4) }, 4, 4, mustNotCall).Status == NavigationSearchStatus.NoPath, "Invalid goals were accepted.");
        Check(Solve(Point.Empty, new Point[0], 4, 4, mustNotCall).Status == NavigationSearchStatus.NoPath, "Empty goals were accepted.");
    }

    private static void MultiGoal()
    {
        Point start = new Point(1, 3);
        var goals = new[] { new Point(3, 3), new Point(1, 0), new Point(3, 3), new Point(-1, 0) };
        Func<Point, bool> passable = p => p.X != 2 || p.Y == 6;
        var search = Solve(start, goals, 7, 7, passable);
        Check(search.Status == NavigationSearchStatus.Found && search.Path.Count == 4, "Multi-goal search must choose shortest reachable route, not nearest straight-line goal.");
        Check(search.Path[search.Path.Count - 1] == new Point(1, 0), "Multi-goal search chose wrong endpoint.");
    }

    private static void IncrementalBudgets()
    {
        var search = new NavigationSearch(Point.Empty, new[] { new Point(90, 90) }, 100, 100, p => true);
        Check(search.MaxExpandedNodes == 100000 && search.MaxElapsedMilliseconds == 500, "Default global budgets changed.");
        Check(!search.Step(0) && search.ExpandedNodes == 0 && search.Status == NavigationSearchStatus.Searching, "Zero slice did work.");
        Check(!search.Step(double.Epsilon) && search.ExpandedNodes == 1, "Positive sub-clock slice must advance one node.");
        int steps = 0;
        while (!search.Step(.0001)) Check(++steps < 1000000, "Incremental search stalled.");
        Check(steps > 0 && search.Status == NavigationSearchStatus.Found && search.Path.Count == 91, "Incremental slices lost frontier state.");
        int expanded = search.ExpandedNodes;
        double elapsed = search.ElapsedMilliseconds;
        Check(search.Step() && search.ExpandedNodes == expanded && search.ElapsedMilliseconds == elapsed, "Terminal Step must be idempotent.");
        var nodeLimit = new NavigationSearch(Point.Empty, new[] { new Point(99, 99) }, 100, 100, p => true);
        nodeLimit.MaxExpandedNodes = 3;
        Check(nodeLimit.Step(double.PositiveInfinity) && nodeLimit.Status == NavigationSearchStatus.BudgetExceeded && nodeLimit.ExpandedNodes == 3 && nodeLimit.Path.Count == 0, "Expansion limit was not enforced.");
        var timeLimit = new NavigationSearch(Point.Empty, new[] { new Point(99, 99) }, 100, 100, p => true);
        timeLimit.MaxElapsedMilliseconds = 0;
        Check(timeLimit.Step() && timeLimit.Status == NavigationSearchStatus.BudgetExceeded && timeLimit.ExpandedNodes == 0, "Zero cumulative time budget was ignored.");
        var cumulative = new NavigationSearch(Point.Empty, new[] { new Point(80, 80) }, 100, 100, p =>
        {
            long started = Stopwatch.GetTimestamp();
            while ((Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency < .05) { }
            return true;
        });
        cumulative.MaxElapsedMilliseconds = 3;
        cumulative.Step(.5);
        double firstElapsed = cumulative.ElapsedMilliseconds;
        Check(firstElapsed > 0, "Search CPU time was not accumulated.");
        while (!cumulative.Step(.5)) { }
        Check(cumulative.Status == NavigationSearchStatus.BudgetExceeded && cumulative.ElapsedMilliseconds >= 3, "Cumulative CPU limit did not span calls.");
        var waiting = new NavigationSearch(Point.Empty, new[] { new Point(1, 1) }, 2, 2, p => true);
        waiting.MaxElapsedMilliseconds = 100;
        long began = Stopwatch.GetTimestamp();
        while ((Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency < 110) { }
        Check(waiting.ElapsedMilliseconds == 0 && waiting.Step() && waiting.Status == NavigationSearchStatus.Found, "Waiting between frames consumed CPU search budget.");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        bool caught = false;
        try { action(); } catch (T) { caught = true; }
        Check(caught, "Expected " + typeof(T).Name);
    }

    private static void InputValidation()
    {
        Throws<ArgumentNullException>(() => new NavigationSearch(Point.Empty, null, 2, 2, p => true));
        Throws<ArgumentNullException>(() => new NavigationSearch(Point.Empty, new[] { new Point(1, 1) }, 2, 2, null));
        Throws<ArgumentOutOfRangeException>(() => new NavigationSearch(Point.Empty, new Point[0], 0, 2, p => true));
        Throws<ArgumentOutOfRangeException>(() => new NavigationSearch(Point.Empty, new Point[0], 2, -1, p => true));
        var search = new NavigationSearch(Point.Empty, new[] { new Point(1, 1) }, 2, 2, p => true);
        Throws<ArgumentOutOfRangeException>(() => search.Step(-1));
        Throws<ArgumentOutOfRangeException>(() => search.Step(double.NaN));
        Throws<ArgumentOutOfRangeException>(() => search.MaxExpandedNodes = -1);
        Throws<ArgumentOutOfRangeException>(() => search.MaxElapsedMilliseconds = double.NaN);
        Throws<ArgumentOutOfRangeException>(() => search.MaxElapsedMilliseconds = -1);
    }

    private static void SparseLargeCoordinates()
    {
        var search = Solve(new Point(int.MaxValue - 3, int.MaxValue - 3), new[] { new Point(int.MaxValue - 2, int.MaxValue - 2) }, int.MaxValue, int.MaxValue, p => true);
        Check(search.Status == NavigationSearchStatus.Found && search.Path.Count == 2, "Sparse search allocated by full map dimensions or overflowed.");
        var distant = new NavigationSearch(Point.Empty, new[] { new Point(int.MaxValue - 1, int.MaxValue - 1) }, int.MaxValue, int.MaxValue, p => true);
        distant.MaxExpandedNodes = 2;
        Check(distant.Step(double.PositiveInfinity) && distant.Status == NavigationSearchStatus.BudgetExceeded, "Large heuristic overflowed.");
    }

    private static int BreadthFirstDistance(Point start, Point[] goals, int width, int height, Func<Point, bool> canEnter)
    {
        var goalSet = new HashSet<Point>(goals);
        var queue = new Queue<Point>();
        var distance = new Dictionary<Point, int>();
        queue.Enqueue(start);
        distance.Add(start, 0);
        while (queue.Count > 0)
        {
            Point current = queue.Dequeue();
            if (goalSet.Contains(current)) return distance[current];
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    var point = new Point(current.X + dx, current.Y + dy);
                    if (point.X < 0 || point.Y < 0 || point.X >= width || point.Y >= height || distance.ContainsKey(point) || !canEnter(point)) continue;
                    distance.Add(point, distance[current] + 1);
                    queue.Enqueue(point);
                }
        }
        return -1;
    }

    private static void RandomizedShortestPaths()
    {
        var random = new Random(83191);
        for (int iteration = 0; iteration < 160; iteration++)
        {
            const int width = 19, height = 15;
            var blocked = new bool[width, height];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++) blocked[x, y] = random.Next(100) < 38;
            Point start = new Point(random.Next(width), random.Next(height));
            var goals = new[] { new Point(random.Next(width), random.Next(height)), new Point(random.Next(width), random.Next(height)), new Point(random.Next(width), random.Next(height)) };
            Func<Point, bool> passable = p => !blocked[p.X, p.Y];
            int shortest = BreadthFirstDistance(start, goals, width, height, passable);
            var search = Solve(start, goals, width, height, passable);
            Check(shortest < 0 ? search.Status == NavigationSearchStatus.NoPath : search.Status == NavigationSearchStatus.Found && search.Path.Count - 1 == shortest, "A* disagreed with BFS at fixture " + iteration);
        }
    }
}