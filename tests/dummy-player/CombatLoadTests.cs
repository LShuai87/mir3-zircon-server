using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using BotContracts;
using Library;
using Library.MirDB;
using Library.SystemModels;
using MirDB;
using Server.Bots;
using Server.DBModels;
using Server.Envir;
using Server.Models;

internal static partial class GameplayTests
{
    static int combatRoles=10, combatSeconds=60;
    sealed class CombatProgress
    {
        public int CharacterId;
        public int Kills;
        public long PickedUp;
        public int PickupActions;
        public long LastPickupActionMilliseconds;
        public long InventoryCount;
        public long LastKillMilliseconds;
        public long LastPickupMilliseconds;
    }
    // Instrument only: damage, rewards and drops still execute the ordinary MonsterObject implementation.
    sealed class MeasuredMonster : MonsterObject
    {
        internal Action<PlayerObject> Killed;
        public override void Die()
        {
            bool alreadyDead=Dead; var owner=EXPOwner;
            base.Die();
            if(!alreadyDead && Dead) Killed(owner);
        }
    }
    static double Percentile(IEnumerable<double> values, double percentile)
    {
        var ordered=values.OrderBy(x=>x).ToArray();
        return ordered.Length==0?0:ordered[(int)((ordered.Length-1)*percentile)];
    }
    static string CombatFailureSummary(string failure) { return failure==null?null:failure.Substring(0,Math.Min(failure.Length,4096)); }
    static void CombatLoad()
    {
        policy.MaxBots=64; policy.MaxMapBots=50;
        var config=Protocol.Json().Deserialize<BotConfiguration>(Protocol.Json().Serialize(configuration));
        config.Version="combat-"+combatRoles; config.Plans[0].Gameplay.MapBotLimit=50;
        config.Instances=Enumerable.Range(0,combatRoles).Select(n=>new BotInstance {Key="fight"+n,Name="BCombat"+n,ProfileKey="warrior",PlanKey="farm",ProvisioningRequestId="e"+n.ToString("x31")}).ToArray();
        manager=new BotManagement(policy,SEnvir.BotCheckpoint);
        var pre=manager.Execute(new Request{Operation="Preflight",Configuration=config},true);
        Assert(pre.Code==Codes.Ok,"combat configuration preflights: "+pre.Message);
        Assert(manager.Execute(new Request{Operation="ActivateConfiguration",Configuration=config,ConfigurationDigest=pre.ConfigurationDigest},true).Code==Codes.Ok,"combat configuration activates");
        foreach(var instance in config.Instances)
        {
            var provision=manager.Execute(new Request{Operation="Provision",InstanceKey=instance.Key,ProvisioningRequestId=instance.ProvisioningRequestId,ConfigurationDigest=pre.ConfigurationDigest},true);
            if(provision.Code!=Codes.Ok) throw new Exception("Combat provision: "+provision.Code+" "+provision.Message);
        }
        var roles=config.Instances.Select(i=>SEnvir.BotCharacterInfoList.Binding.Single(b=>b.InstanceKey==i.Key).Character).ToArray();
        var progress=roles.ToDictionary(c=>c.Index,c=>new CombatProgress{CharacterId=c.Index});
        var info=SEnvir.MonsterInfoList.CreateNewObject(); info.MonsterName="CombatLoadMob"; info.Level=1;
        info.Stats[Stat.Health]=1; info.Experience=0; info.MoveDelay=1000; info.AttackDelay=1000;
        var db=(Session)typeof(SEnvir).GetField("Session",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
        var drop=db.GetCollection<DropInfo>().CreateNewObject(); drop.Monster=info; drop.Item=npcLoot; drop.Chance=1; drop.Amount=1;
        string endpoint=Endpoint(),proxyEndpoint=Endpoint(),token=new string('q',40),configPath=Path.Combine(root,"combat-bots.json");
        Environment.SetEnvironmentVariable("ZIRCON_B_FIXTURE_TOKEN",token);
        File.WriteAllText(executable+".config","<configuration><appSettings><add key='Endpoint' value='"+proxyEndpoint+"'/><add key='ServiceId' value='fixture'/><add key='TokenEnvironment' value='ZIRCON_B_FIXTURE_TOKEN'/></appSettings></configuration>");
        File.WriteAllText(configPath,Protocol.Json().Serialize(config));
        var timer=Stopwatch.StartNew(); var origin=SEnvir.Now; var slices=new List<double>(); var windows=new List<int>();
        var trace=new System.Collections.Concurrent.ConcurrentQueue<string>();
        var pickups=new System.Collections.Concurrent.ConcurrentQueue<Tuple<long,long>>();
        var seenPickups=new HashSet<string>();
        long started=-1,nextSpawn=0,nextWindow=0; int spawned=0,kills=0,previousKills=0,lastHalfKills=0; string failure=null;
        bool measuring=false,cleanExit=false,cleanRoles=false,passed=false; double checkpointMs=0;
        var host=Process.GetCurrentProcess(); TimeSpan hostCpu=host.TotalProcessorTime,botCpu=TimeSpan.Zero;
        int gen0=GC.CollectionCount(0),gen1=GC.CollectionCount(1),gen2=GC.CollectionCount(2);
        long loadMilliseconds=0,hostWorkingSet=0,botWorkingSet=0; double hostCpuMs=0,botCpuMs=0; bool captured=false;
        int gen0Delta=0,gen1Delta=0,gen2Delta=0;
        session=null; lease=null;
        world=new BotWorld(); coordinator=new BotCoordinator("fixture",()=>timer.ElapsedMilliseconds,world,new BotLimits(),manager); coordinator.Ready();
        try
        {
            using(var gateway=new BotGateway(endpoint,token,"fixture",coordinator,new BotLimits(),timer,message=>SEnvir.Log(message)))
            using(var proxy=new FaultProxy(proxyEndpoint,endpoint,false))
            using(var service=new Service())
            {
                proxy.Trace=(request,response)=>
                {
                    long elapsed=timer.ElapsedMilliseconds;
                    trace.Enqueue(Protocol.Json().Serialize(new { elapsedMs=elapsed, operation=request?.Operation, role=request?.CharacterId, sequence=request?.CommandSeq, action=request?.Action, payload=request?.Payload, code=response.Code, results=response.Results?.Select(r=>new {r.State,r.Code,r.Observation}), observations=response.Observations }));
                    if(request?.Operation=="Command" && request.Action=="Loot" && response.Code==Codes.Ok && response.Results?.Any(r=>r.State=="Succeeded")==true && seenPickups.Add(request.CharacterId+":"+request.CommandSeq))
                        pickups.Enqueue(Tuple.Create(request.CharacterId,elapsed));
                };
                gateway.Start();
                Action capture=()=>
                {
                    if(captured) return;
                    captured=true; loadMilliseconds=started<0?0:timer.ElapsedMilliseconds-started;
                    host.Refresh(); service.Process.Refresh(); hostWorkingSet=host.WorkingSet64;
                    hostCpuMs=(host.TotalProcessorTime-hostCpu).TotalMilliseconds;
                    try { botCpuMs=(service.Process.TotalProcessorTime-botCpu).TotalMilliseconds; botWorkingSet=service.Process.WorkingSet64; } catch(InvalidOperationException) { }
                    gen0Delta=GC.CollectionCount(0)-gen0; gen1Delta=GC.CollectionCount(1)-gen1; gen2Delta=GC.CollectionCount(2)-gen2;
                };
                Action pump=()=>
                {
                    SEnvir.Now=origin.AddMilliseconds(timer.ElapsedMilliseconds);
                    var watch=Stopwatch.StartNew(); gateway.Pump();
                    foreach(var p in SEnvir.Players.ToArray()) p.StartProcess();
                    // Synthetic small map: process ordinary monsters, item expiry, NPCs and their delayed actions.
                    // This is not a replacement for the production loop's active-object time slicing or real sockets.
                    foreach(var obj in map.Objects.Where(o=>!(o is PlayerObject)).ToArray()) if(obj.Node!=null) obj.StartProcess();
                    if(measuring) slices.Add(watch.Elapsed.TotalMilliseconds);
                    foreach(var role in roles)
                    {
                        long count=role.Player==null?0:role.Player.Inventory.Where(i=>i?.Info==npcLoot).Sum(i=>i.Count);
                        var metric=progress[role.Index];
                        if(measuring && count>metric.InventoryCount) { metric.PickedUp+=count-metric.InventoryCount; metric.LastPickupMilliseconds=timer.ElapsedMilliseconds-started; }
                        if(measuring) metric.InventoryCount=count;
                    }
                    Tuple<long,long> pickup;
                    while(pickups.TryDequeue(out pickup))
                        if(measuring && pickup.Item2>=started) { var metric=progress[(int)pickup.Item1]; metric.PickupActions++; metric.LastPickupActionMilliseconds=pickup.Item2-started; }
                    if(measuring && timer.ElapsedMilliseconds>=nextSpawn)
                    {
                        nextSpawn=timer.ElapsedMilliseconds+2000;
                        int missing=combatRoles-map.Objects.OfType<MeasuredMonster>().Count(m=>!m.Dead);
                        for(int attempt=0;missing>0 && attempt<combatRoles*8;attempt++)
                        {
                            var point=new Point(SEnvir.Random.Next(10,22),SEnvir.Random.Next(10,22));
                            var cell=map.GetCell(point);
                            if(cell.Objects!=null && cell.Objects.Any(o=>!o.Dead && (o is PlayerObject || o is MonsterObject))) continue;
                            var mob=new MeasuredMonster{MonsterInfo=info,Killed=owner=> { if(!measuring) return; kills++; if(timer.ElapsedMilliseconds-started>=combatSeconds*500L) lastHalfKills++; CombatProgress metric; if(owner!=null && progress.TryGetValue(owner.Character.Index,out metric))  { metric.Kills++; metric.LastKillMilliseconds=timer.ElapsedMilliseconds-started; } }};
                            if(mob.Spawn(map.Info,point)) { spawned++; missing--; }
                        }
                    }
                };
                try
                {
                    Until(pump,()=>service.Has("Registered:"),"combat independent service registers",service);
                    service.Send("reload "+configPath);
                    Until(pump,()=>service.Has("Configuration active:"),"combat independent service activates configuration",service);
                    foreach(var role in roles) service.Send("run "+role.Index);
                    Until(pump,()=>roles.All(c=>c.Player!=null) && service.Count("Gameplay started:")==combatRoles,combatRoles+" combat brains and ordinary roles online",service);
                    hostCpu=host.TotalProcessorTime; botCpu=service.Process.TotalProcessorTime;
                    gen0=GC.CollectionCount(0); gen1=GC.CollectionCount(1); gen2=GC.CollectionCount(2);
                    started=timer.ElapsedMilliseconds; nextWindow=started+15000; measuring=true;
                    while(timer.ElapsedMilliseconds-started<combatSeconds*1000L)
                    {
                        pump();
                        if(service.Process.HasExited || roles.Any(c=>c.Player==null) || service.Has("Gameplay stopped:") || service.Has("Lease lost:") || service.Has("Session lost:") || service.Has("NotConnected:"))
                            throw new Exception("Combat load lost a role, brain or control session. "+service);
                        if(timer.ElapsedMilliseconds>=nextWindow)
                        {
                            windows.Add(kills-previousKills); previousKills=kills; nextWindow+=15000;
                            Console.WriteLine("COMBAT WINDOW: elapsedMs="+(timer.ElapsedMilliseconds-started)+" kills="+kills+" pickedUp="+progress.Values.Sum(p=>p.PickedUp));
                            service.Send("bots");
                        }
                        Thread.Sleep(10);
                    }
                    measuring=false; capture(); windows.Add(kills-previousKills);
                    service.Send("bots");
                    Assert(progress.Values.All(p=>p.Kills>=2),"every combat role makes repeated ordinary kills");
                    Assert(progress.Values.All(p=>p.PickedUp>=2),"every combat role picks up repeated real combat drops");
                    Assert(progress.Values.All(p=>p.PickupActions>=2),"every combat role completes at least two distinct successful loot commands");
                    Assert(progress.Values.All(p=>p.LastKillMilliseconds>=combatSeconds*500L && p.LastPickupMilliseconds>=combatSeconds*500L && p.LastPickupActionMilliseconds>=combatSeconds*500L),"every combat role kills and picks up in second half of observation period");
                    Assert(Percentile(slices,0.95)<=50 && slices.Max()<=1000,"synthetic player/monster/gateway slices meet local p95 50ms and max 1000ms guard (not target SLO)");
                    Assert(Percentile(proxy.Latencies,0.95)<=1000,"synthetic HTTP p95 meets local 1000ms guard");
                    var save=Stopwatch.StartNew(); Assert(SEnvir.BotCheckpoint(),"combat full isolated MirDB checkpoint"); save.Stop(); checkpointMs=save.Elapsed.TotalMilliseconds;
                    service.Send("quit"); Until(pump,()=>service.Process.HasExited,"combat service unregisters and exits",service); service.Process.WaitForExit(); cleanExit=service.Process.ExitCode==0;
                    Until(pump,()=>roles.All(c=>c.Player==null),"combat ordinary roles clean up after unregister",service); cleanRoles=true;
                    Assert(cleanExit,"combat independent service exits with code zero"); passed=true;
                }
                catch(Exception ex) { failure=ex.ToString(); File.WriteAllText(Path.Combine(root,"combat-failure.log"),failure); throw; }
                finally
                {
                    measuring=false; capture();
                    var metric=new {status=passed?"passed":"failed",failure=CombatFailureSummary(failure),failureArtifact=failure==null?null:"combat-failure.log",httpMetricsScope="whole control session including startup and cleanup",roles=combatRoles,requestedSeconds=combatSeconds,mode="synthetic-sustained-ordinary-combat",serverGC=System.Runtime.GCSettings.IsServerGC,
                        durationMilliseconds=loadMilliseconds,includingCleanupMilliseconds=started<0?0:timer.ElapsedMilliseconds-started,spawned,kills,lastHalfKills,perRole=progress.Values.ToArray(),killWindows=windows.ToArray(),
                        requests=proxy.Requests,responseBytes=proxy.Bytes,maxResponseBytes=proxy.MaxBytes,p95RoundTripMilliseconds=Percentile(proxy.Latencies,0.95),
                        p95PlayerMonsterGatewaySliceMilliseconds=Percentile(slices,0.95),maxPlayerMonsterGatewaySliceMilliseconds=slices.Count==0?0:slices.Max(),
                        hostCpuMilliseconds=hostCpuMs,botCpuMilliseconds=botCpuMs,hostWorkingSet,botWorkingSet,
                        gen0Collections=gen0Delta,gen1Collections=gen1Delta,gen2Collections=gen2Delta,checkpointMilliseconds=checkpointMs,cleanExit,cleanRoles,
                        limitations="24x24 synthetic map, weak 1HP monsters, fixture replenishes ordinary mobs every 2s; no real client, production scheduler or production-scale save; not a long soak."};
                    File.WriteAllLines(Path.Combine(root,"combat-trace.jsonl"),trace.ToArray());
                    File.WriteAllText(Path.Combine(root,"combat-service.log"),service.ToString());
                    string json=Protocol.Json().Serialize(metric); File.WriteAllText(Path.Combine(root,"combat-"+combatRoles+".json"),json);
                    Console.WriteLine("COMBAT METRICS: "+json);
                }
            }
        }
        finally { world.Shutdown(); }
    }
}
