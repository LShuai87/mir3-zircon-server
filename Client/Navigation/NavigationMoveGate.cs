using System;
using System.Drawing;

namespace Client.Navigation
{
    public enum MoveAcknowledgement
    {
        None,
        CurrentRoute,
        RetiredRoute,
        Mismatch
    }

    /// <summary>
    /// Tracks one movement packet actually enqueued by the navigation controller.
    /// Changing or cancelling the route must not reset this gate: the outstanding
    /// packet still has to be consumed before another navigation move is sent.
    /// This class is used on the client's scene thread.
    /// </summary>
    public sealed class NavigationMoveGate
    {
        private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(5);

        public bool Pending { get; private set; }
        public long NavigationId { get; private set; }
        public long MapEpoch { get; private set; }
        public Point Start { get; private set; }
        public Point End { get; private set; }
        public int Direction { get; private set; }
        public int Distance { get; private set; }
        public DateTime SentAt { get; private set; }

        /// <summary>
        /// Records the actual packet, without revalidating movement legality.
        /// Returns false without changing the snapshot if a packet is outstanding,
        /// including one sent for an older route.
        /// </summary>
        public bool TryBegin(long navigationId, long mapEpoch, Point start, Point end, int direction, int distance, DateTime now)
        {
            if (Pending) return false;
            NavigationId = navigationId;
            MapEpoch = mapEpoch;
            Start = start;
            End = end;
            Direction = direction;
            Distance = distance;
            SentAt = now;
            Pending = true;
            return true;
        }

        /// <summary>
        /// Consumes an own-object movement acknowledgement, even on mismatch.
        /// Copy any needed pending snapshot before calling: all fields are reset.
        /// Only an exact acknowledgement with both active identities may advance
        /// the current route; a valid acknowledgement of an old route may not.
        /// </summary>
        public MoveAcknowledgement Complete(Point location, int direction, int distance, long currentNavigationId, long currentMapEpoch)
        {
            if (!Pending) return MoveAcknowledgement.None;
            bool matchesPacket = location == End && direction == Direction && distance == Distance;
            bool matchesRoute = NavigationId == currentNavigationId && MapEpoch == currentMapEpoch;
            Reset();
            if (!matchesPacket) return MoveAcknowledgement.Mismatch;
            return matchesRoute ? MoveAcknowledgement.CurrentRoute : MoveAcknowledgement.RetiredRoute;
        }

        /// <summary>
        /// Consumes a server location correction. Only a correction to this
        /// packet's start for the active route is an ordinary movement refusal.
        /// A different location must be treated by the controller as displacement.
        /// Copy the snapshot before calling if that decision needs its fields.
        /// </summary>
        public bool Reject(Point location, long currentNavigationId, long currentMapEpoch)
        {
            if (!Pending) return false;
            bool refusal = NavigationId == currentNavigationId && MapEpoch == currentMapEpoch && location == Start;
            Reset();
            return refusal;
        }

        /// <summary>
        /// Inspects the pending packet's five-second deadline without consuming it.
        /// The controller handles the timeout and then calls Reset, allowing it to
        /// inspect the pending route identity before cancelling or reporting it.
        /// Frame callers must use the same clock as the actual send timestamp.
        /// </summary>
        public bool TimedOut(DateTime now)
        {
            return Pending && now >= SentAt && now - SentAt >= ResponseTimeout;
        }

        /// <summary>
        /// Clears transport state after timeout, map-epoch change or disconnect.
        /// Do not call merely because a target changes or navigation is cancelled.
        /// </summary>
        public void Reset()
        {
            Pending = false;
            NavigationId = 0;
            MapEpoch = 0;
            Start = Point.Empty;
            End = Point.Empty;
            Direction = 0;
            Distance = 0;
            SentAt = default(DateTime);
        }
    }
}