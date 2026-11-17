using System;
using System.Collections.Generic;
using System.Linq;
using BotContracts;

namespace BotService
{
    // Explicit, session-local enrollment. Never provisions, seeds, or resumes after a lost session.
    internal sealed class PlanBatch
    {
        internal readonly string Key;
        internal readonly GameplayPlan Plan;
        internal readonly long[] Roles;
        internal readonly HashSet<long> Suppressed = new HashSet<long>();
        internal readonly HashSet<long> Stopping = new HashSet<long>();
        internal int Count;
        internal PlanBatch(string key, GameplayPlan plan, IEnumerable<long> roles, int count)
        { Key=key; Plan=plan; Roles=roles.OrderBy(id=>id).ToArray(); Count=count; }
        internal void Stop(long id, GameplayBrain brain)
        {
            // A timed shutdown must not erase an existing fault or an unresolved asset intent.
            if(brain?.HaltReason!=null || brain?.Pending!=null && brain.Pending.Action!="MoveTo" && brain.Pending.Action!="Attack" && brain.Pending.Action!="Inspect" && brain.Pending.Action!="Spawn" && brain.Pending.Action!="Revive") Suppressed.Add(id);
            Stopping.Add(id);
            if(brain!=null) brain.HaltReason=brain.HaltReason ?? "Plan reduced or outside activity hours.";
        }
        internal BatchStep Next(DateTime now, IDictionary<long, GameplayBrain> brains, IDictionary<long, LeaseView> leases)
        {
            foreach(var id in Stopping.Where(id=>!brains.ContainsKey(id) && !leases.ContainsKey(id)).ToArray()) Stopping.Remove(id);
            int target=now.Hour>=Plan.StartHourUtc && now.Hour<Plan.EndHourUtc ? Count : 0;
            var live=Roles.Where(id=>brains.ContainsKey(id) || leases.ContainsKey(id)).ToArray();
            var retry=live.Where(id=>Stopping.Contains(id) && !brains.ContainsKey(id)).ToArray();
            if(retry.Length>0) return new BatchStep { CharacterId=retry[0] };
            var desired=new HashSet<long>(Roles.Take(target).Where(id=>!Suppressed.Contains(id)));
            var stop=live.Where(id=>!Stopping.Contains(id) && !desired.Contains(id)).OrderByDescending(id=>id).ToArray();
            if(stop.Length>0) return new BatchStep { CharacterId=stop[0] };
            if(Stopping.Count>0) return null;
            foreach(long id in Roles)
                if(desired.Contains(id) && !brains.ContainsKey(id) && !leases.ContainsKey(id))
                    return new BatchStep { CharacterId=id, Start=true };
            return null;
        }
    }
    internal sealed class BatchStep { internal long CharacterId; internal bool Start; }
}
