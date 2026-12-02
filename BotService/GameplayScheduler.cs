using System;
using System.Collections.Generic;
using System.Linq;
using BotContracts;

namespace BotService
{
    internal static partial class Program
    {
        static readonly Dictionary<long,GameplayBrain> Brains=new Dictionary<long,GameplayBrain>();
        static int brainTurn, startTurn;
        static readonly HashSet<long> PendingGameplayStarts=new HashSet<long>();
        static long nextGameplayStart;
        static bool GameplayCommand(string line)
        {
            if(line=="bots") { foreach(var b in Brains) Console.WriteLine(b.Key+" "+b.Value.State+" cycles="+b.Value.Cycles+" deaths="+b.Value.Deaths+" pending="+b.Value.Pending?.CommandId+" "+(b.Value.HaltReason??b.Value.WaitReason)); return true; }
            var parts=line.Split(' '); if(parts[0]!="run" && parts[0]!="stop") return false;
            long id; if(parts.Length!=2 || !long.TryParse(parts[1],out id) || id<=0) throw new ArgumentException("Expected run/stop characterId.");
            if(parts[0]=="stop") { if(PendingGameplayStarts.Remove(id)) Console.WriteLine("Pending run cancelled: "+id); SuppressBatchRole(id); GameplayBrain stopping; if(Brains.TryGetValue(id,out stopping)) stopping.HaltReason="Operator stopped."; Operate("release "+id); return true; }
            if(Batches.Values.Any(b=>b.Roles.Contains(id))) throw new ArgumentException("Role is managed by a plan; use plan-start or plan-stop.");
            if(PendingGameplayStarts.Count>=64 && !PendingGameplayStarts.Contains(id)) throw new ArgumentException("Pending run limit reached.");
            PendingGameplayStarts.Add(id);
            try { if(StartGameplay(id)) PendingGameplayStarts.Remove(id); }
            catch(ArgumentException) { PendingGameplayStarts.Remove(id); throw; }
            catch(System.IO.IOException) { PendingGameplayStarts.Remove(id); throw; }
            return true;
        }
        // False retains startup intent while cleanup or an idempotent List/Acquire is unresolved.
        static bool StartGameplay(long id)
        {
            GameplayBrain existing;
            if(Brains.TryGetValue(id,out existing))
            { if(existing.HaltReason!=null) return false; Console.WriteLine("Already running: "+id); return true; }
            if(pendingActivation!=null || configuration==null || configurationDigest==null) throw new ArgumentException("Reload and activate configuration before run.");
            BotBindingView binding=null; long cursor=0;
            for(int page=0;page<3;page++)
            {
                var list=SessionRequest("List"); list.AfterCursor=cursor; var response=Send(list);
                if(response.Code!=Codes.Ok) { Show(response); return response.Code!=Codes.Busy && response.Code!=Codes.Unknown && response.Code!=Codes.NotReady; }
                binding=response.Bindings?.FirstOrDefault(x=>x.CharacterId==id);
                if(binding!=null || !response.HistoryTruncated) break; cursor=response.Cursor;
            }
            if(binding==null || binding.ConfigurationDigest!=configurationDigest) throw new ArgumentException("Role/configuration mismatch.");
            var instance=configuration.Instances.Single(x=>x.Key==binding.InstanceKey);
            var plan=configuration.Plans.Single(x=>x.Key==instance.PlanKey).Gameplay;
            if(plan==null) throw new ArgumentException("Role has no gameplay plan.");
            if(Brains.Values.Count(b=>b.Plan.HuntMapId==plan.HuntMapId)>=plan.MapBotLimit) throw new ArgumentException("Hunt-map quota reached.");
            var acquire=SessionRequest("Acquire"); acquire.CharacterId=id;
            var acquired=ExecuteRoleRequest(acquire,id);
            if(acquired.Code==Codes.Busy || acquired.Code==Codes.Unknown || acquired.Code==Codes.NotReady) return false;
            if(acquired.Code!=Codes.Ok || acquired.Lease==null) return true;
            var brain=new GameplayBrain(plan); Brains.Add(id,brain);
            brain.Pending=Envelope(id,new Request{Action="Spawn"});
            Console.WriteLine("Gameplay started: "+id); return true;
        }
        static void TickGameplayStarts()
        {
            if(PendingGameplayStarts.Count==0 || uptime.ElapsedMilliseconds<nextGameplayStart || GameplayMaintenanceDue()) return;
            nextGameplayStart=uptime.ElapsedMilliseconds+250;
            var ids=PendingGameplayStarts.ToArray(); long id=ids[startTurn%ids.Length]; startTurn=(startTurn+1)%ids.Length;
            try { if(StartGameplay(id)) PendingGameplayStarts.Remove(id); }
            catch(Exception ex) when(ex is ArgumentException || ex is System.IO.IOException)
            { PendingGameplayStarts.Remove(id); Console.WriteLine("Configuration/command rejected: "+ex.Message); }
        }
        static Request Envelope(long id,Request command)
        {
            var lease=Leases[id]; var request=SessionRequest("Command");
            request.CharacterId=id; request.Generation=lease.Generation; request.FencingToken=lease.FencingToken;
            long sequence; Sequences.TryGetValue(lease.FencingToken,out sequence); request.CommandSeq=sequence+1; Sequences[lease.FencingToken]=request.CommandSeq;
            request.CommandId=Protocol.CommandId(lease.FencingToken,request.CommandSeq); request.Action=command.Action; request.Payload=command.Payload; request.Item=command.Item; request.QuoteDigest=command.QuoteDigest;
            return request;
        }
        static void TickBrains()
        {
            var ids=Brains.Keys.ToArray();
            var budget=new GameplayBudget(()=>uptime.ElapsedMilliseconds,GameplayMaintenanceDue);
            for(int n=0;n<Math.Min(16,ids.Length) && budget.Available;n++)
            {
                long id=ids[brainTurn%ids.Length];
                // Advance before I/O, including lost responses, so a failing role cannot starve peers.
                brainTurn=(brainTurn+1)%ids.Length;
                GameplayBrain brain; if(!Brains.TryGetValue(id,out brain)) continue;
                if(!Leases.ContainsKey(id)) { SuppressBatchRole(id); Brains.Remove(id); continue; }
                if(brain.HaltReason!=null)
                { if(!budget.Take()) break; SuppressBatchRole(id); Console.WriteLine("Gameplay stopped: "+id+" "+brain.HaltReason); ReleaseGameplayLease(id); continue; }
                var observe=SessionRequest("Observe"); observe.CharacterIds=new[]{id};
                bool expired=GameplayDispatch.Visit(brain,observe,
                    request=>budget.Take()?Send(request):null,
                    command=>Envelope(id,command),
                    ()=>new HashSet<uint>(Brains.Where(b=>b.Key!=id).Select(b=>b.Value.ClaimedTarget(DateTime.UtcNow)).Where(target=>target!=0)),
                    ()=>DateTime.UtcNow);
                if(expired) { SuppressBatchRole(id); Brains.Remove(id); }
            }
        }
        static void ReleaseGameplayLease(long id)
        {
            // Internal cleanup must not cancel an explicit run queued after stop-all.
            LeaseView lease; if(!Leases.TryGetValue(id,out lease)) return;
            var request=SessionRequest("Release"); request.CharacterId=id;
            request.Generation=lease.Generation; request.FencingToken=lease.FencingToken;
            ExecuteRoleRequest(request,id);
        }
        static bool GameplayMaintenanceDue()
        {
            long now=uptime.ElapsedMilliseconds;
            if(now>=nextHeartbeat) return true;
            return Leases.Values.Any(lease=>!nextRenewal.ContainsKey(lease.FencingToken) || now>=nextRenewal[lease.FencingToken]);
        }
    }
}
