using System;
using System.Collections.Generic;
using System.Linq;
using BotContracts;

namespace BotService
{
    // Limits new HTTP work between maintenance passes. A request already in flight keeps
    // the transport timeout; the slice deadline is checked before starting each request.
    internal sealed class GameplayBudget
    {
        readonly Func<long> clock;
        readonly Func<bool> maintenanceDue;
        readonly long started;
        int requests;
        internal GameplayBudget(Func<long> clock, Func<bool> maintenanceDue)
        { this.clock=clock; this.maintenanceDue=maintenanceDue; started=clock(); }
        internal bool Available { get { return requests<32 && clock()-started<200 && !maintenanceDue(); } }
        internal bool Take() { if(!Available) return false; requests++; return true; }
    }

    internal static class GameplayCadence
    {
        // Pace idle/fast iterations to 50ms from their start. Slow bounded work already
        // paid that interval; return to maintenance without adding another fixed sleep.
        internal static int Delay(bool hasLeases,int failures,long elapsedMilliseconds,bool registered=false)
        {
            // Keep maintenance responsive while reconciling a live session after transport loss.
            if(registered && failures!=0) return 250;
            if(failures!=0 || !hasLeases) return Math.Min(10000,2000*Math.Max(1,failures));
            return (int)Math.Max(0,50-elapsedMilliseconds);
        }
    }

    internal static class GameplayDispatch
    {
        // send returns null when the slice has yielded. Never replace an unresolved envelope.
        // At most one old receipt, one fresh observation and one new command per visit.
        internal static bool Visit(GameplayBrain brain, Request observe, Func<Request,Response> send,
            Func<Request,Request> envelope, Func<ISet<uint>> claims, Func<DateTime> now)
        {
            if(brain.HaltReason!=null) return false;
            if(brain.Pending!=null)
            {
                if(Receipt(brain,send,now)) return true;
                if(brain.Pending!=null || brain.HaltReason!=null) return false;
            }
            var snapshot=send(observe);
            if(snapshot==null) return false;
            if(snapshot.Code==Codes.LeaseExpired || snapshot.Code==Codes.SessionExpired) return true;
            if(snapshot.Code!=Codes.Ok || snapshot.Observations?.Length!=1) return false;
            var claimed=claims();
            // Only pure transitions reuse this snapshot. Any issued command ends the visit;
            // its effects require a later fresh observation before another decision.
            for(int step=0;step<4;step++)
            {
                var next=brain.Decide(snapshot.Observations[0],now(),claimed);
                if(next!=null)
                {
                    brain.Pending=envelope(next);
                    brain.QueryPendingEquip=false;
                    return Receipt(brain,send,now);
                }
                if(brain.HaltReason!=null || brain.WaitReason!=null) break;
            }
            return false;
        }
        static bool Receipt(GameplayBrain brain,Func<Request,Response> send,Func<DateTime> now)
        {
            var pending=brain.Pending;
            bool equip=pending.Action=="Equip", query=brain.QueryPendingEquip;
            var request=query ? new Request { Version=pending.Version, Operation="Results", ServiceId=pending.ServiceId,
                ProcessInstanceId=pending.ProcessInstanceId, ServerRunId=pending.ServerRunId, ServiceSessionId=pending.ServiceSessionId,
                CharacterId=pending.CharacterId, Generation=pending.Generation, FencingToken=pending.FencingToken,
                CommandIds=new[]{pending.CommandId} } : pending;
            // Mark before I/O: a thrown transport error cannot distinguish a lost send from a lost receipt.
            if(equip) brain.QueryPendingEquip=true;
            var response=send(request);
            if(response==null || response.Code==Codes.Busy || response.Code==Codes.NotReady || response.Code==Codes.Draining)
            { brain.QueryPendingEquip=query; return false; }
            if(response.Code==Codes.LeaseExpired || response.Code==Codes.SessionExpired) return true;
            if(equip && !query && response.Code==Codes.Unknown) return false;
            if(response.Code==Codes.Unknown || response.Code==Codes.Conflict || response.Code==Codes.Forbidden || response.Code==Codes.Invalid)
            { brain.HaltReason="Unresolved command: "+response.Code; return false; }
            if(response.Code!=Codes.Ok) return false;
            var result=response.Results?.FirstOrDefault(r=>r.CommandId==pending.CommandId);
            if(equip && !query && (result==null || result.State=="Unknown")) return false;
            if(result==null) { brain.HaltReason="Missing command receipt."; return false; }
            brain.Complete(result,now());
            return false;
        }
    }
}
