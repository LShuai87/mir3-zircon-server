using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using BotContracts;
using BotDiagnostics;
using Server.Bots;
using Server.Envir;

internal static class T204PairEntry
{
    public static int Main(string[] args) { return GameplayTests.RunPair(args); }
}

// Only the generated fixture gateway calls these hooks. All writes to game state
// still go through the ordinary coordinator on its owner thread.
internal static class PairHooks
{
    internal static bool Block, ArmEquip, ViaProxy;
    internal static int Blocked, EquipAttempts, EquipExecutions, Replays, Releases, Registers;
    internal static Request Renew, Equip;
    internal static Response Renewal, Registration;
    internal static string EquipTrace, EquipState;
    internal static long EquipAt, ObserveAt, LastServiceDeadline;
    internal static readonly List<string> ExactQueries = new List<string>();
    internal static readonly ConcurrentQueue<object> Timeline = new ConcurrentQueue<object>();
    internal static Response Execute(BotCoordinator owner, Request r, string trace)
    {
        var scopedEquip = ArmEquip && r.Operation=="Command" && r.Action=="Equip";
        bool dropped = Block || scopedEquip && ++EquipAttempts>1;
        if(Block) Blocked++;
        if(scopedEquip && dropped && !Block) Replays++;
        var reply = dropped ? new Response{Code=Codes.Busy} : owner.Execute(r);
        if(r.Operation=="Release" || r.Operation=="Unregister") Releases++;
        if(!dropped && reply.Code==Codes.Ok)
        {
            LastServiceDeadline=reply.ServiceDeadlineMs;
            if(r.Operation=="RenewLease") {Renew=r; Renewal=reply;}
            if(r.Operation=="Register") {Registration=reply; Registers++;}
            if(r.Operation=="Observe") ObserveAt=reply.ServerTimeMs;
            if(r.Operation=="Results" && r.CommandIds?.Length==1 && Equip!=null &&
                r.ServiceSessionId==Equip.ServiceSessionId && r.Generation==Equip.Generation &&
                r.FencingToken==Equip.FencingToken && r.CharacterId==Equip.CharacterId)
                ExactQueries.Add(r.CommandIds[0]);
            if(scopedEquip)
            {
                Equip=r; EquipAt=reply.ServerTimeMs; EquipState=reply.Results?.SingleOrDefault()?.State;
                EquipExecutions++; Volatile.Write(ref EquipTrace,trace);
            }
        }
        Timeline.Enqueue(new {qpc=Stopwatch.GetTimestamp(), trace, r.Operation, r.Action, r.CharacterId,
            r.ServiceSessionId, r.Generation, r.FencingToken, r.CommandId, r.CommandIds,
            reply.Code, reply.ServerTimeMs, reply.ServiceDeadlineMs, reply.Lease, dropped});
        return reply;
    }
    internal static bool Withhold(string trace)
    {
        return trace!=null && trace==Volatile.Read(ref EquipTrace) && EquipState=="Succeeded";
    }
}

internal static partial class GameplayTests
{
    static readonly List<object> pairChecks = new List<object>();
    static int pairPassed;
    static void PairCheck(string name, Action action)
    {
        long begin=Stopwatch.GetTimestamp(); string error=null;
        try {action();}
        catch(Exception ex) {error=ex.Message.Split('\n')[0].Trim(); Console.Error.WriteLine(ex);}
        if(error==null) pairPassed++;
        pairChecks.Add(new {name, passed=error==null, error, begin, end=Stopwatch.GetTimestamp()});
        Console.WriteLine("PAIR CHECK: "+name+" "+(error==null ? "PASS" : "FAIL: "+error));
    }
    static Request PairOwned(Request envelope, string operation)
    {
        return new Request {Operation=operation, ServiceId=envelope.ServiceId, ProcessInstanceId=envelope.ProcessInstanceId,
            ServerRunId=envelope.ServerRunId, ServiceSessionId=envelope.ServiceSessionId,
            CharacterId=envelope.CharacterId, Generation=envelope.Generation, FencingToken=envelope.FencingToken};
    }
    static void PairNote(string stage, object data)
    {
        Console.WriteLine("PAIR NOTE: "+stage+" "+Protocol.Json().Serialize(data));
    }
    internal static int RunPair(string[] args)
    {
        if(args.Length!=4 || (args[3]!="proxy" && args[3]!="direct")) throw new ArgumentException("root marker service proxy|direct required");
        root=Path.GetFullPath(args[0]); executable=Path.GetFullPath(args[2]);
        if(!string.Equals(Path.GetDirectoryName(root),Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(root).StartsWith("ZirconBotGameplayTests-",StringComparison.Ordinal) ||
            File.ReadAllText(Path.Combine(root,".fixture"))!=args[1] ||
            !executable.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Refusing nonfixture paths");
        bool clean=false;
        try
        {
            PairNote("runtime",new {pid=Process.GetCurrentProcess().Id, serverGC=System.Runtime.GCSettings.IsServerGC,
                mode=args[3], qpcFrequency=Stopwatch.Frequency, trace=BotRuntimeTrace.Enabled});
            Assert(System.Runtime.GCSettings.IsServerGC && BotRuntimeTrace.Enabled,"Server GC and application trace active");
            Setup(); world.Shutdown();
            var second=SEnvir.BotCharacterInfoList.Binding.Single(b=>b.InstanceKey=="beta").Character;
            string endpoint=Endpoint(), proxyEndpoint=Endpoint(), token=Id()+Id(), configPath=Path.Combine(root,"b-bots.json");
            Environment.SetEnvironmentVariable("ZIRCON_B_FIXTURE_TOKEN",token);
            var selected=args[3]=="proxy" ? proxyEndpoint : endpoint;
            File.WriteAllText(executable+".config","<configuration><appSettings><add key=\"Endpoint\" value=\""+selected+"\"/><add key=\"ServiceId\" value=\"fixture\"/><add key=\"TokenEnvironment\" value=\"ZIRCON_B_FIXTURE_TOKEN\"/></appSettings></configuration>");
            File.WriteAllText(configPath,Protocol.Json().Serialize(configuration));
            var timer=Stopwatch.StartNew(); var origin=SEnvir.Now; var limits=new BotLimits();
            PairHooks.ViaProxy=args[3]=="proxy";
            Assert(limits.ServiceTimeoutMs==10000 && limits.LeaseTimeoutMs==10000,"original session and lease deadlines");
            world=new BotWorld(); coordinator=new BotCoordinator("fixture",()=>timer.ElapsedMilliseconds,world,limits,manager); coordinator.Ready();
            using(var gateway=new BotGateway(endpoint,token,"fixture",coordinator,limits,timer))
            using(var proxy=args[3]=="proxy" ? new FaultProxy(proxyEndpoint,endpoint,false) : null)
            {
                gateway.Start();
                Action pump=()=>{
                    SEnvir.Now=origin.AddMilliseconds(timer.ElapsedMilliseconds);
                    foreach(var p in SEnvir.Players.ToArray()) for(int n=p.ActionList.Count-1;n>=0;n--)
                        if(p.ActionList[n].Time<=SEnvir.Now) {var a=p.ActionList[n]; p.ActionList.RemoveAt(n); p.ProcessAction(a);}
                    gateway.Pump();
                };
                using(var service=new Service())
                {
                    PairNote("service",new {pid=service.Process.Id});
                    Until(pump,()=>service.Has("Registered:"),"register",service);
                    service.Send("reload "+configPath); Until(pump,()=>service.Has("Configuration active:"),"activate",service);
                    service.Send("run "+character.Index);
                    Until(pump,()=>P!=null && PairHooks.Renewal!=null && PairHooks.ObserveAt>0 && service.Count("Gameplay started:")==1,"first role running and renewing",service);
                    PairCheck("within-deadline",()=>{
                        var before=PairHooks.Renewal; var player=P; var start=timer.ElapsedMilliseconds;
                        var sessionDeadline=PairHooks.LastServiceDeadline;
                        var repeats=PairHooks.Blocked;
                        PairHooks.Block=true;
                        try {Until(pump,()=>timer.ElapsedMilliseconds>=start+3200,"short interruption",service);}
                        finally {PairHooks.Block=false;}
                        var reopen=timer.ElapsedMilliseconds;
                        Until(pump,()=>PairHooks.Renewal!=before && PairHooks.ObserveAt>=reopen,"renew and observe after short interruption",service);
                        var after=PairHooks.Renewal;
                        PairNote("short",new {start,reopen,blocked=PairHooks.Blocked-repeats,renewedAt=after.ServerTimeMs, observedAt=PairHooks.ObserveAt,
                            oldSessionDeadline=sessionDeadline, oldLeaseDeadline=before.Lease.DeadlineMs,
                            oldSession=before.ServiceSessionId, newSession=after.ServiceSessionId, oldLease=before.Lease, newLease=after.Lease});
                        Assert(PairHooks.Blocked>repeats && Math.Max(after.ServerTimeMs,PairHooks.ObserveAt)<Math.Min(sessionDeadline,before.Lease.DeadlineMs),"renewal and observation completed before both original deadlines");
                        Assert(before.ServerRunId==after.ServerRunId && before.ServiceSessionId==after.ServiceSessionId &&
                            before.Lease.Generation==after.Lease.Generation && before.Lease.FencingToken==after.Lease.FencingToken &&
                            P==player && coordinator.ActiveLeaseCount==1 && service.Count("Gameplay started:")==1 &&
                            PairHooks.Registers==1 && !service.Has("Session lost:"),"same control and player without restart or duplicate brain");
                    });
                    PairCheck("natural-expiry",()=>{
                        var before=PairHooks.Renewal; var old=PairOwned(PairHooks.Renew,"RenewLease");
                        var serviceDeadline=PairHooks.LastServiceDeadline;
                        var releases=PairHooks.Releases; var blocked=PairHooks.Blocked;
                        var start=timer.ElapsedMilliseconds;
                        long offlineAt=-1, noLeasesAt=-1, end=Math.Max(serviceDeadline,before.Lease.DeadlineMs);
                        PairHooks.Block=true;
                        try
                        {
                            Until(()=>{pump(); if(P==null && offlineAt<0) offlineAt=timer.ElapsedMilliseconds;
                                if(coordinator.ActiveLeaseCount==0 && noLeasesAt<0) noLeasesAt=timer.ElapsedMilliseconds;},
                                ()=>timer.ElapsedMilliseconds>=end && offlineAt>=0 && noLeasesAt>=0,"natural cleanup past original deadlines",service);
                        }
                        finally {PairHooks.Block=false;}
                        var stale=coordinator.Execute(old);
                        PairNote("expiry",new {start,offlineAt,noLeasesAt, checkedAt=timer.ElapsedMilliseconds,
                            serviceDeadline, before.Lease.DeadlineMs, blocked=PairHooks.Blocked-blocked,
                            releaseRequests=PairHooks.Releases-releases, stale=stale.Code});
                        Assert(PairHooks.Blocked>blocked && PairHooks.Releases==releases && PairHooks.Renewal==before &&
                            offlineAt>=Math.Min(serviceDeadline,before.Lease.DeadlineMs) && P==null &&
                            coordinator.ActiveLeaseCount==0 && stale.Code==Codes.SessionExpired,"deadline, not Release, removed player and lease and rejected stale ownership");
                        Until(pump,()=>PairHooks.Registers>=2 && service.Count("Registered:")>=2,"client re-registers after expiry",service);
                        var registered=PairHooks.Registration;
                        var idleUntil=timer.ElapsedMilliseconds+2400;
                        Until(pump,()=>timer.ElapsedMilliseconds>=idleUntil,"new session remains idle",service);
                        PairNote("new-session",new {oldSession=before.ServiceSessionId, newSession=registered.ServiceSessionId,
                            starts=service.Count("Gameplay started:"), activeLeases=coordinator.ActiveLeaseCount, playerOnline=P!=null});
                        Assert(registered.ServiceSessionId!=before.ServiceSessionId && P==null && coordinator.ActiveLeaseCount==0 &&
                            service.Count("Gameplay started:")==1,"fresh session never revives the expired role");
                    });
                    PairCheck("equip-query",()=>{
                        int active=service.Count("Configuration active:");
                        service.Send("reload "+configPath); Until(pump,()=>service.Count("Configuration active:")>active,"activate under fresh session",service);
                        int timeouts=service.Count("NotConnected: Timeout");
                        PairHooks.ArmEquip=true;
                        service.Send("run "+second.Index);
                        Until(pump,()=>PairHooks.Equip!=null,"first Equip executed",service);
                        var original=PairHooks.Equip;
                        Assert(original.CharacterId==second.Index && PairHooks.EquipState=="Succeeded","ordinary Equip succeeded before response was withheld");
                        Until(pump,()=>service.Count("NotConnected: Timeout")>timeouts,"client did not receive the Equip receipt in 4000ms",service);
                        var query=PairOwned(original,"Results"); query.CommandIds=new[]{original.CommandId};
                        var result=coordinator.Execute(query);
                        var observe=PairOwned(original,"Observe"); observe.CharacterIds=new[]{original.CharacterId};
                        var seen=coordinator.Execute(observe);
                        var item=seen.Observations?.SingleOrDefault()?.Gameplay?.Items.SingleOrDefault(x=>x.Ref?.InstanceId==original.Item.InstanceId);
                        var receipt=result.Results?.SingleOrDefault();
                        PairNote("read-only",new {original.CommandId, original.CharacterId, original.Generation, original.FencingToken,
                            equipAt=PairHooks.EquipAt, queryAt=result.ServerTimeMs, resultCode=result.Code, receipt, observeCode=seen.Code, item});
                        Assert(result.Code==Codes.Ok && receipt?.CommandId==original.CommandId && receipt.State=="Succeeded" &&
                            seen.Code==Codes.Ok && item?.ItemId==weapon.Index && item.Ref.Container=="Equipment" &&
                            item.Ref.Slot==Protocol.Json().Deserialize<GameplayIntent>(original.Payload).EquipmentSlot,
                            "read-only exact Results and Observe confirm the same weapon instance and slot");
                    });
                    PairCheck("equip-client-no-resend",()=>{
                        Assert(PairHooks.Equip!=null && PairHooks.EquipState=="Succeeded","Equip fault reached");
                        var until=timer.ElapsedMilliseconds+1800;
                        Until(pump,()=>timer.ElapsedMilliseconds>=until,"watch automatic receipt reconciliation",service);
                        var id=PairHooks.Equip.CommandId;
                        var queries=PairHooks.ExactQueries.Count(x=>x==id);
                        PairNote("equip-client",new {id, PairHooks.EquipAttempts, PairHooks.EquipExecutions, PairHooks.Replays, queries});
                        Assert(PairHooks.EquipAttempts==1 && PairHooks.EquipExecutions==1 && PairHooks.Replays==0 && queries>0,
                            "client must query original Equip result without any Command resend");
                    });
                    service.Send("quit"); Until(pump,()=>service.Process.HasExited,"normal service quit",service);
                    service.Process.WaitForExit(); Assert(service.Process.ExitCode==0,"service exited zero");
                    Assert(P==null && second.Player==null && coordinator.ActiveLeaseCount==0,"normal quit left no players or leases");
                }
            }
            world.Shutdown(); clean=true;
        }
        catch(Exception ex) {Console.Error.WriteLine(ex); foreach(var line in SEnvir.DisplayLogs) Console.Error.WriteLine(line);}
        finally
        {
            File.WriteAllLines(Path.Combine(root,"ingress.jsonl"),PairHooks.Timeline.Select(x=>Protocol.Json().Serialize(x)));
            File.WriteAllText(Path.Combine(root,"pair-checks.json"),Protocol.Json().Serialize(new {clean,checks=pairChecks}));
        }
        return clean && pairPassed==4 ? 0 : 1;
    }
}
