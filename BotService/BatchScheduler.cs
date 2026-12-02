using System;
using System.Collections.Generic;
using System.Linq;
using BotContracts;

namespace BotService
{
    internal static partial class Program
    {
        static readonly Dictionary<string, PlanBatch> Batches = new Dictionary<string, PlanBatch>();
        static long nextBatch;
        static int batchTurn;
        static void SuppressBatchRole(long id)
        { foreach(var batch in Batches.Values) if(batch.Roles.Contains(id) && !batch.Stopping.Contains(id)) batch.Suppressed.Add(id); }
        static bool BatchCommand(string line)
        {
            if(line=="plans")
            {
                foreach(var b in Batches.Values) Console.WriteLine("Plan: "+b.Key+" target="+b.Count+" active="+b.Roles.Count(id=>Brains.ContainsKey(id))+" suppressed="+b.Suppressed.Count+" utc="+b.Plan.StartHourUtc+".."+b.Plan.EndHourUtc);
                return true;
            }
            if(line=="stop-all")
            {
                Batches.Clear();
                if(PendingGameplayStarts.Count>0) Console.WriteLine("Pending runs cancelled: "+PendingGameplayStarts.Count);
                PendingGameplayStarts.Clear();
                foreach(var brain in Brains.Values) brain.HaltReason="Operator stopped all roles.";
                nextBatch=0; return true;
            }
            var parts=line.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length==0 || parts[0]!="plan-start" && parts[0]!="plan-stop") return false;
            if(parts.Length<2 || parts.Length>3 || parts[0]=="plan-stop" && parts.Length!=2) throw new ArgumentException("Expected plan-start KEY [COUNT] or plan-stop KEY.");
            PlanBatch existing;
            if(parts[0]=="plan-stop")
            {
                if(Batches.TryGetValue(parts[1],out existing)) existing.Count=0;
                nextBatch=0; return true;
            }
            if(pendingActivation!=null || configuration==null || configurationDigest==null) throw new ArgumentException("Reload and activate configuration first.");
            var configured=configuration.Plans.SingleOrDefault(p=>p.Key==parts[1]);
            if(configured?.Gameplay==null) throw new ArgumentException("Unknown gameplay plan.");
            var keys=new HashSet<string>(configuration.Instances.Where(i=>i.PlanKey==parts[1]).Select(i=>i.Key));
            int count=Math.Min(keys.Count,configured.Gameplay.MapBotLimit);
            if(parts.Length==3 && !int.TryParse(parts[2],out count) || count<1 || count>keys.Count || count>configured.Gameplay.MapBotLimit) throw new ArgumentException("Count exceeds configured instances or map quota.");
            if(Batches.TryGetValue(parts[1],out existing))
            { existing.Stopping.RemoveWhere(id=>!Brains.ContainsKey(id) && !Leases.ContainsKey(id)); if(existing.Stopping.Count>0 || existing.Roles.Any(id=>Brains.ContainsKey(id) && Brains[id].HaltReason!=null)) throw new ArgumentException("Wait for stopping roles to release before reenabling a plan."); existing.Count=count; existing.Suppressed.Clear(); nextBatch=0; Console.WriteLine("Plan enabled: "+parts[1]+" target="+count); return true; }
            var bindings=new List<BotBindingView>(); long cursor=0;
            for(int page=0;page<3;page++)
            {
                var request=SessionRequest("List"); request.AfterCursor=cursor; var response=Send(request);
                if(response.Code!=Codes.Ok) { Show(response); return true; }
                if(response.Bindings!=null) bindings.AddRange(response.Bindings.Where(b=>keys.Contains(b.InstanceKey)));
                if(!response.HistoryTruncated) break; cursor=response.Cursor;
            }
            if(bindings.Count!=keys.Count || bindings.Any(b=>b.ProvisionState!="Ready" || !b.Enabled || b.Paused || b.Issue!=null || b.ConfigurationDigest!=configurationDigest)) throw new ArgumentException("Provision and enable every enrolled instance before plan-start.");
            if(bindings.Any(b=>Brains.ContainsKey(b.CharacterId) || Leases.ContainsKey(b.CharacterId) || PendingGameplayStarts.Contains(b.CharacterId))) throw new ArgumentException("Stop individual roles before enrolling their plan.");
            Batches.Add(parts[1],new PlanBatch(parts[1],configured.Gameplay,bindings.Select(b=>b.CharacterId),count));
            nextBatch=0; Console.WriteLine("Plan enabled: "+parts[1]+" target="+count); return true;
        }
        static void TickBatches()
        {
            if(uptime.ElapsedMilliseconds<nextBatch || Batches.Count==0) return;
            nextBatch=uptime.ElapsedMilliseconds+1000;
            var batches=Batches.Values.ToArray();
            for(int n=0;n<batches.Length;n++)
            {
                var batch=batches[(batchTurn+n)%batches.Length];
                var step=batch.Next(DateTime.UtcNow,Brains,Leases);
                if(step==null)
                {
                    if(batch.Count==0 && !batch.Roles.Any(roleId=>Brains.ContainsKey(roleId) || Leases.ContainsKey(roleId))) Batches.Remove(batch.Key);
                    continue;
                }
                batchTurn=(batchTurn+n+1)%batches.Length;
                long id=step.CharacterId;
                if(!step.Start)
                {
                    GameplayBrain brain; Brains.TryGetValue(id,out brain); batch.Stop(id,brain);
                    if(brain==null) ReleaseGameplayLease(id);
                    return;
                }
                if(Brains.Values.Count(b=>b.Plan.HuntMapId==batch.Plan.HuntMapId)>=batch.Plan.MapBotLimit) return;
                try
                {
                    if(StartGameplay(id) && !Brains.ContainsKey(id)) batch.Suppressed.Add(id);
                }
                catch(ArgumentException ex) { batch.Suppressed.Add(id); Console.WriteLine("Plan role blocked: "+id+" "+ex.Message); }
                return;
            }
        }
    }
}
