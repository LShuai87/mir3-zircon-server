using System;
using System.Drawing;
using Client.Navigation;

internal static class NavigationMoveGateTests
{
    private static readonly Point Origin = new Point(30, 40);
    private static readonly Point Destination = new Point(32, 40);
    private static readonly DateTime Now = new DateTime(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc);
    private static int checks;

    private static int Main()
    {
        try
        {
            EmptyGate();
            ActualMoveSnapshotAndSingleFlight();
            CurrentRouteConfirmation();
            CancellationAndReplacement();
            MismatchedAcknowledgements();
            DuplicateAcknowledgements();
            MapEpochAndDisconnect();
            Refusals();
            Timeout();
            Console.WriteLine("NavigationMoveGate: PASS ({0} checks).", checks);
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

    private static void CheckEmpty(NavigationMoveGate gate)
    {
        Check(!gate.Pending && gate.NavigationId == 0 && gate.MapEpoch == 0, "Gate retained pending identity after reset.");
        Check(gate.Start == Point.Empty && gate.End == Point.Empty && gate.Direction == 0 && gate.Distance == 0 && gate.SentAt == default(DateTime), "Gate retained packet fields after reset.");
    }

    private static NavigationMoveGate Started(long route = 11, long epoch = 22)
    {
        var gate = new NavigationMoveGate();
        Check(gate.TryBegin(route, epoch, Origin, Destination, 2, 2, Now), "First actual packet was rejected.");
        return gate;
    }

    private static void EmptyGate()
    {
        var gate = new NavigationMoveGate();
        CheckEmpty(gate);
        Check(gate.Complete(Destination, 2, 2, 11, 22) == MoveAcknowledgement.None, "Unsolicited acknowledgement was accepted.");
        Check(!gate.Reject(Origin, 11, 22), "Unsolicited refusal was accepted.");
        Check(!gate.TimedOut(DateTime.MaxValue), "Empty gate timed out.");
        gate.Reset();
        CheckEmpty(gate);
    }

    private static void ActualMoveSnapshotAndSingleFlight()
    {
        var gate = Started();
        Check(gate.Pending && gate.NavigationId == 11 && gate.MapEpoch == 22, "Actual packet identity was not recorded.");
        Check(gate.Start == Origin && gate.End == Destination && gate.Direction == 2 && gate.Distance == 2 && gate.SentAt == Now, "Actual packet snapshot was not recorded.");
        Check(!gate.TryBegin(11, 22, Destination, new Point(34, 40), 2, 2, Now.AddMilliseconds(100)), "A second packet entered the same route in flight.");
        Check(!gate.TryBegin(99, 88, Point.Empty, new Point(1, 1), 3, 1, Now.AddSeconds(1)), "A new route replaced the outstanding packet.");
        Check(gate.NavigationId == 11 && gate.MapEpoch == 22 && gate.Start == Origin && gate.End == Destination && gate.Direction == 2 && gate.Distance == 2 && gate.SentAt == Now, "Failed TryBegin mutated the outstanding packet.");
    }

    private static void CurrentRouteConfirmation()
    {
        var gate = Started();
        Check(gate.Complete(Destination, 2, 2, 11, 22) == MoveAcknowledgement.CurrentRoute, "Exact current-route acknowledgement was not accepted.");
        CheckEmpty(gate);
        Check(gate.TryBegin(11, 22, Destination, new Point(33, 40), 2, 1, Now.AddMilliseconds(300)), "Acknowledgement did not unblock the next actual packet.");
        Check(gate.Complete(new Point(33, 40), 2, 1, 11, 22) == MoveAcknowledgement.CurrentRoute, "Shortened final step was not acknowledged.");
        CheckEmpty(gate);
        Check(gate.TryBegin(long.MaxValue, long.MaxValue - 1, Origin, new Point(33, 40), 2, 3, Now), "Long identities or mounted distance were rejected.");
        Check(gate.Complete(new Point(33, 40), 2, 3, long.MaxValue, long.MaxValue - 1) == MoveAcknowledgement.CurrentRoute, "Long identities were truncated.");
    }

    private static void CancellationAndReplacement()
    {
        var gate = Started();
        // Cancelling changes the controller's active ID; it does not retract C.Move.
        const long cancelledRoute = 0;
        Check(gate.Pending && !gate.TryBegin(12, 22, Origin, Destination, 2, 2, Now.AddMilliseconds(10)), "Cancellation allowed another move before the old acknowledgement.");
        Check(gate.Complete(Destination, 2, 2, cancelledRoute, 22) == MoveAcknowledgement.RetiredRoute, "Cancelled route acknowledgement could advance the active route.");
        CheckEmpty(gate);
        gate = Started();
        Check(gate.Complete(Destination, 2, 2, 12, 22) == MoveAcknowledgement.RetiredRoute, "Old target acknowledgement was attributed to its replacement.");
        Check(gate.TryBegin(12, 22, Destination, new Point(32, 41), 4, 1, Now.AddMilliseconds(100)), "Retired acknowledgement did not release the flight slot.");
        Check(gate.Complete(new Point(32, 41), 4, 1, 12, 22) == MoveAcknowledgement.CurrentRoute, "Replacement route could not advance on its own packet.");
    }

    private static void MismatchedAcknowledgements()
    {
        var gate = Started();
        Check(gate.Complete(new Point(31, 40), 2, 2, 11, 22) == MoveAcknowledgement.Mismatch, "Wrong end location advanced the route.");
        CheckEmpty(gate);
        gate = Started();
        Check(gate.Complete(Destination, 3, 2, 11, 22) == MoveAcknowledgement.Mismatch, "Wrong direction advanced the route.");
        CheckEmpty(gate);
        gate = Started();
        Check(gate.Complete(Destination, 2, 1, 11, 22) == MoveAcknowledgement.Mismatch, "Wrong distance advanced the route.");
        CheckEmpty(gate);
        gate = Started();
        Check(gate.Complete(Origin, 2, 2, 99, 88) == MoveAcknowledgement.Mismatch, "Packet mismatch was hidden by retired route identity.");
        CheckEmpty(gate);
    }

    private static void DuplicateAcknowledgements()
    {
        var gate = Started();
        Check(gate.Complete(Destination, 2, 2, 11, 22) == MoveAcknowledgement.CurrentRoute, "Initial acknowledgement failed.");
        Check(gate.Complete(Destination, 2, 2, 11, 22) == MoveAcknowledgement.None, "Duplicate acknowledgement advanced route twice.");
        Check(!gate.Reject(Origin, 11, 22), "Duplicate refusal changed the route.");
        Check(gate.TryBegin(12, 22, Destination, new Point(32, 41), 4, 1, Now), "Next route could not begin.");
        Check(gate.Complete(Destination, 2, 2, 12, 22) == MoveAcknowledgement.Mismatch, "Late duplicate advanced a different pending move.");
        CheckEmpty(gate);
    }

    private static void MapEpochAndDisconnect()
    {
        var gate = Started();
        Check(gate.Complete(Destination, 2, 2, 11, 23) == MoveAcknowledgement.RetiredRoute, "Old map epoch advanced route with reused navigation ID.");
        CheckEmpty(gate);
        gate = Started();
        gate.Reset();
        CheckEmpty(gate);
        Check(gate.Complete(Destination, 2, 2, 11, 23) == MoveAcknowledgement.None, "Old map acknowledgement survived epoch reset.");
        Check(gate.TryBegin(11, 24, Origin, Destination, 2, 2, Now), "Map reentry could not create a new pending packet.");
        gate.Reset();
        Check(!gate.TimedOut(Now.AddSeconds(10)) && gate.Complete(Destination, 2, 2, 11, 24) == MoveAcknowledgement.None, "Disconnected transport retained state.");
    }

    private static void Refusals()
    {
        var gate = Started();
        Check(gate.Reject(Origin, 11, 22), "Current route's unchanged start was not classified as refusal.");
        CheckEmpty(gate);
        Check(!gate.Reject(Origin, 11, 22), "Duplicate refusal was accepted.");
        gate = Started();
        Check(!gate.Reject(new Point(29, 40), 11, 22), "Forced displacement was classified as ordinary refusal.");
        CheckEmpty(gate);
        gate = Started();
        Check(!gate.Reject(Destination, 11, 22), "Correction at destination was classified as refusal at start.");
        CheckEmpty(gate);
        gate = Started();
        Check(!gate.Reject(Origin, 12, 22), "Retired route refusal requested a new-route retry.");
        CheckEmpty(gate);
        gate = Started();
        Check(!gate.Reject(Origin, 11, 23), "Old epoch refusal requested a new-map retry.");
        CheckEmpty(gate);
    }

    private static void Timeout()
    {
        var gate = Started();
        Check(!gate.TimedOut(Now.AddTicks(-1)), "Clock moving backwards caused a timeout.");
        Check(!gate.TimedOut(Now), "New packet was already timed out.");
        Check(!gate.TimedOut(Now.AddSeconds(5).AddTicks(-1)), "Packet timed out before five seconds.");
        Check(gate.TimedOut(Now.AddSeconds(5)), "Five-second deadline was missed.");
        Check(gate.TimedOut(Now.AddMinutes(1)), "Overdue packet was not detected.");
        Check(gate.Pending && gate.NavigationId == 11 && gate.MapEpoch == 22 && gate.SentAt == Now, "Timeout inspection destroyed the snapshot needed by the controller.");
        Check(!gate.TryBegin(12, 22, Origin, Destination, 2, 2, Now.AddSeconds(6)), "Overdue packet was silently overwritten without timeout handling.");
        // Controller observes timeout, retires the route, then releases transport.
        gate.Reset();
        CheckEmpty(gate);
        Check(!gate.TimedOut(Now.AddSeconds(6)), "Reset left a timeout armed.");
        Check(gate.Complete(Destination, 2, 2, 12, 22) == MoveAcknowledgement.None, "Late acknowledgement after timeout advanced new route.");
        Check(gate.TryBegin(12, 22, Origin, Destination, 2, 2, Now.AddSeconds(6)), "Handled timeout did not release the pending slot.");
        Check(!gate.TimedOut(Now.AddSeconds(10)), "New packet inherited previous deadline.");
        Check(gate.TimedOut(Now.AddSeconds(11)), "New packet did not receive its own deadline.");
    }
}