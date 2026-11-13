using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;

namespace Client.Navigation
{
    public enum NavigationSearchStatus
    {
        Searching,
        Found,
        NoPath,
        BudgetExceeded
    }

    /// <summary>
    /// Incremental eight-direction A*. The caller owns an immutable passability snapshot
    /// and discards this instance when its navigation request is cancelled.
    /// </summary>
    public sealed class NavigationSearch
    {
        private sealed class Node
        {
            public Point Position;
            public long Cost;
            public long Heuristic;
            public long Sequence;
            public Node Parent;
            public bool Closed;
            public int HeapIndex = -1;
        }

        private readonly int width;
        private readonly int height;
        private readonly Func<Point, bool> canEnter;
        private readonly HashSet<Point> goals = new HashSet<Point>();
        private readonly Dictionary<Point, Node> nodes = new Dictionary<Point, Node>();
        private readonly List<Node> open = new List<Node>();
        private long nextSequence;
        private long elapsedTicks;
        private int maxExpandedNodes = 100000;
        private double maxElapsedMilliseconds = 500;

        public NavigationSearchStatus Status { get; private set; }
        public IReadOnlyList<Point> Path { get; private set; }
        public int ExpandedNodes { get; private set; }
        public double ElapsedMilliseconds
        {
            get { return elapsedTicks * 1000.0 / Stopwatch.Frequency; }
        }

        public int MaxExpandedNodes
        {
            get { return maxExpandedNodes; }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException("value");
                maxExpandedNodes = value;
            }
        }

        public double MaxElapsedMilliseconds
        {
            get { return maxElapsedMilliseconds; }
            set
            {
                if (double.IsNaN(value) || value < 0) throw new ArgumentOutOfRangeException("value");
                maxElapsedMilliseconds = value;
            }
        }

        public NavigationSearch(Point start, IEnumerable<Point> goals, int width, int height, Func<Point, bool> canEnter)
        {
            if (goals == null) throw new ArgumentNullException("goals");
            if (canEnter == null) throw new ArgumentNullException("canEnter");
            if (width <= 0) throw new ArgumentOutOfRangeException("width");
            if (height <= 0) throw new ArgumentOutOfRangeException("height");
            this.width = width;
            this.height = height;
            this.canEnter = canEnter;
            Path = new List<Point>().AsReadOnly();
            Status = NavigationSearchStatus.Searching;

            if (!InBounds(start))
            {
                Status = NavigationSearchStatus.NoPath;
                return;
            }

            // Do not query a cell outside the map. The start may be blocked by the
            // player's own occupancy or a portal: leaving that cell is permitted.
            foreach (Point goal in goals)
                if (InBounds(goal)) this.goals.Add(goal);

            if (this.goals.Contains(start))
            {
                Path = new List<Point> { start }.AsReadOnly();
                Status = NavigationSearchStatus.Found;
                return;
            }
            if (this.goals.Count == 0)
            {
                Status = NavigationSearchStatus.NoPath;
                return;
            }

            var first = new Node { Position = start, Heuristic = Estimate(start), Sequence = nextSequence++ };
            nodes.Add(start, first);
            Push(first);
        }

        /// <summary>
        /// Advances search for a slice and returns true only for a terminal status.
        /// Budgets are checked between node expansions (at most eight passability
        /// queries per expansion). Time spent waiting between calls is excluded.
        /// A zero slice performs no work; a positive slice advances at least one node
        /// if global limits permit. Positive infinity runs until a global limit.
        /// </summary>
        public bool Step(double budgetMilliseconds = 2)
        {
            if (double.IsNaN(budgetMilliseconds) || budgetMilliseconds < 0)
                throw new ArgumentOutOfRangeException("budgetMilliseconds");
            if (Status != NavigationSearchStatus.Searching) return true;

            long began = Stopwatch.GetTimestamp();
            bool advanced = false;
            try
            {
                while (Status == NavigationSearchStatus.Searching)
                {
                    if (open.Count == 0)
                    {
                        Finish(NavigationSearchStatus.NoPath);
                        break;
                    }
                    double sliceElapsed = (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
                    if (ExpandedNodes >= maxExpandedNodes || ElapsedMilliseconds + sliceElapsed >= maxElapsedMilliseconds)
                    {
                        Finish(NavigationSearchStatus.BudgetExceeded);
                        break;
                    }
                    if (budgetMilliseconds == 0 || (advanced && sliceElapsed >= budgetMilliseconds)) break;

                    Node current = Pop();
                    advanced = true;
                    if (goals.Contains(current.Position))
                    {
                        var result = new List<Point>();
                        for (Node node = current; node != null; node = node.Parent) result.Add(node.Position);
                        result.Reverse();
                        Path = result.AsReadOnly();
                        Finish(NavigationSearchStatus.Found);
                        break;
                    }

                    current.Closed = true;
                    ExpandedNodes++;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0) continue;
                            Point next = new Point(current.Position.X + dx, current.Position.Y + dy);
                            if (!InBounds(next)) continue;
                            Node node;
                            bool visited = nodes.TryGetValue(next, out node);
                            if (visited && node.Closed) continue;
                            long cost = current.Cost + 10;
                            if (visited && cost >= node.Cost) continue;
                            if (!canEnter(next)) continue;

                            if (!visited)
                            {
                                node = new Node
                                {
                                    Position = next,
                                    Cost = cost,
                                    Heuristic = Estimate(next),
                                    Parent = current,
                                    Sequence = nextSequence++
                                };
                                nodes.Add(next, node);
                                Push(node);
                            }
                            else
                            {
                                node.Cost = cost;
                                node.Parent = current;
                                SiftUp(node.HeapIndex);
                            }
                        }
                    }
                }
            }
            finally
            {
                elapsedTicks += Stopwatch.GetTimestamp() - began;
            }
            return Status != NavigationSearchStatus.Searching;
        }

        private bool InBounds(Point point)
        {
            return point.X >= 0 && point.Y >= 0 && point.X < width && point.Y < height;
        }

        private long Estimate(Point point)
        {
            long best = long.MaxValue;
            foreach (Point goal in goals)
            {
                long distance = Math.Max(Math.Abs((long)goal.X - point.X), Math.Abs((long)goal.Y - point.Y));
                if (distance < best) best = distance;
            }
            return best * 10;
        }

        private void Finish(NavigationSearchStatus status)
        {
            Status = status;
            // Keep only the public coordinate result, not the explored parent graph.
            nodes.Clear();
            open.Clear();
        }

        private static bool Earlier(Node left, Node right)
        {
            long leftTotal = left.Cost + left.Heuristic;
            long rightTotal = right.Cost + right.Heuristic;
            if (leftTotal != rightTotal) return leftTotal < rightTotal;
            if (left.Heuristic != right.Heuristic) return left.Heuristic < right.Heuristic;
            return left.Sequence < right.Sequence;
        }

        private void Push(Node node)
        {
            node.HeapIndex = open.Count;
            open.Add(node);
            SiftUp(node.HeapIndex);
        }

        private Node Pop()
        {
            Node result = open[0];
            Node last = open[open.Count - 1];
            open.RemoveAt(open.Count - 1);
            result.HeapIndex = -1;
            if (open.Count > 0)
            {
                open[0] = last;
                last.HeapIndex = 0;
                int index = 0;
                while (index < open.Count / 2)
                {
                    int child = index * 2 + 1;
                    if (child + 1 < open.Count && Earlier(open[child + 1], open[child])) child++;
                    if (!Earlier(open[child], open[index])) break;
                    Swap(index, child);
                    index = child;
                }
            }
            return result;
        }

        private void SiftUp(int index)
        {
            while (index > 0)
            {
                int parent = (index - 1) / 2;
                if (!Earlier(open[index], open[parent])) break;
                Swap(index, parent);
                index = parent;
            }
        }

        private void Swap(int first, int second)
        {
            Node temporary = open[first];
            open[first] = open[second];
            open[second] = temporary;
            open[first].HeapIndex = first;
            open[second].HeapIndex = second;
        }
    }
}