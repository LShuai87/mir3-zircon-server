using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BotContracts;
using BotDiagnostics;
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

    static (HttpStatusCode Status, Response Reply, double Milliseconds) TeardownRequest(string endpoint, string token, Request request)
    {
        var timer = Stopwatch.StartNew();
        var http = (HttpWebRequest)WebRequest.Create(endpoint);
        http.Proxy = null;
        http.AllowAutoRedirect = false;
        http.Timeout = http.ReadWriteTimeout = 4000;
        http.Method = "POST";
        http.ContentType = "application/json";
        http.Headers["Authorization"] = "Bearer " + token;
        http.Headers[BotRuntimeTrace.Header] = Id();
        byte[] data = Encoding.UTF8.GetBytes(Protocol.Json().Serialize(request));
        http.ContentLength = data.Length;
        using (var stream = http.GetRequestStream()) stream.Write(data, 0, data.Length);
        HttpWebResponse response;
        try { response = (HttpWebResponse)http.GetResponse(); }
        catch (WebException ex) when (ex.Response is HttpWebResponse) { response = (HttpWebResponse)ex.Response; }
        using (response)
        using (var reader = new StreamReader(response.GetResponseStream()))
            return (response.StatusCode, Protocol.Json().Deserialize<Response>(reader.ReadToEnd()), timer.Elapsed.TotalMilliseconds);
    }

    static void TeardownCase(string name, bool useProxy, bool testDeadline)
    {
        string endpoint = Endpoint(), client = useProxy ? Endpoint() : endpoint, token = Id();
        var timer = Stopwatch.StartNew();
        long now = 0;
        var limits = new BotLimits(); // Keep the production gateway, session and lease defaults.
        var adapter = new BotWorld();
        var owner = new BotCoordinator("fixture", () => testDeadline ? now : timer.ElapsedMilliseconds, adapter, limits, manager);
        owner.Ready();
        try
        {
            using (var gateway = new BotGateway(endpoint, token, "fixture", owner, limits, timer))
            using (var proxy = useProxy ? new FaultProxy(client, endpoint, false) : null)
            {
                gateway.Start();
                Response Send(Request request)
                {
                    var pending = Task.Run(() => TeardownRequest(client, token, request));
                    Until(gateway.Pump, () => pending.IsCompleted, name + " HTTP " + request.Operation + " completes");
                    return pending.GetAwaiter().GetResult().Reply;
                }
                Request Register() => new Request { Operation = "Register", ServiceId = "fixture", ProcessInstanceId = Id(), RegistrationRequestId = Id() };
                var identity = Register();
                var old = Send(identity);
                Assert(old.Code == Codes.Ok, name + " old process registers");
                Request OwnedBy(Request registration, Response session, string operation, LeaseView role = null) => new Request
                {
                    Operation = operation, ServiceId = "fixture", ProcessInstanceId = registration.ProcessInstanceId,
                    ServerRunId = session.ServerRunId, ServiceSessionId = session.ServiceSessionId, CharacterId = character.Index,
                    Generation = role?.Generation ?? 0, FencingToken = role?.FencingToken
                };
                if (testDeadline) now = 1; // Lease outlives the session by 1ms, so lease expiry cannot mask a missed session sweep.
                var acquired = Send(OwnedBy(identity, old, "Acquire"));
                Assert(acquired.Code == Codes.Ok && acquired.Lease != null && acquired.Lease.State == "Active", name + " old lease active");
                var roleLease = acquired.Lease;
                Request CommandFor(string action, long seq)
                {
                    var request = OwnedBy(identity, old, "Command", roleLease);
                    request.Action = action; request.CommandSeq = seq; request.CommandId = Protocol.CommandId(roleLease.FencingToken, seq);
                    return request;
                }
                var spawn = Send(CommandFor("Spawn", 1));
                var player = character.Player;
                var connection = character.Account.Connection;
                Assert(spawn.Results?.Single().State == "Succeeded" && player != null && connection != null,
                    name + " ordinary role online before teardown");
                var despawn = CommandFor("Despawn", 2);

                if (!testDeadline)
                {
                    // Mimic post-combat teardown: wait for real queue admission, then checkpoint without pumping.
                    // A real Despawn would remove this idle player if the expired request were executed later.
                    var pending = Task.Run(() => TeardownRequest(client, token, despawn));
                    Until(() => { }, () => gateway.QueueDepth > 0 || pending.IsCompleted, name + " command reaches gateway admission");
                    Assert(gateway.QueueDepth == 1 && !pending.IsCompleted, name + " command queued and not yet answered before checkpoint");
                    Assert(SEnvir.BotCheckpoint(), name + " isolated MirDB checkpoint succeeds without pumping");
                    Assert(pending.Wait(20000), name + " expiry client finishes without pumping");
                    var expired = pending.GetAwaiter().GetResult();
                    Console.WriteLine("TEARDOWN HTTP: " + name + " status=" + (int)expired.Status + " code=" + expired.Reply?.Code + " elapsedMs=" + expired.Milliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture));
                    Assert(expired.Status == HttpStatusCode.ServiceUnavailable && expired.Reply?.Code == Codes.Busy &&
                        expired.Reply.Message == "Admission expired before game-thread acceptance." && expired.Milliseconds < 4000,
                        name + " client reads full gateway expiry response inside original 4s");
                    gateway.Pump();
                    var query = OwnedBy(identity, old, "Results", roleLease);
                    query.CommandIds = new[] { despawn.CommandId };
                    var receipt = Send(query).Results?.Single();
                    Assert(gateway.QueueDepth == 0 && character.Player == player && character.Account.Connection == connection && receipt?.CommandId == despawn.CommandId &&
                        receipt.State == "Unknown" && receipt.Code == Codes.Unknown, name + " expired command did not execute or leave a receipt after pump resumes");
                    return;
                }

                // Only the fixture coordinator clock is controlled. No shortened lease or logical wait is used.
                Assert(old.ServiceDeadlineMs - old.ServerTimeMs == 10000 && roleLease.DeadlineMs - acquired.ServerTimeMs == 10000 &&
                    roleLease.DeadlineMs == old.ServiceDeadlineMs + 1, name + " original 10s deadlines; lease outlives session by 1ms");
                player.CombatTime = SEnvir.Now.AddSeconds(-10); // No fight-logout grace in this boundary test.
                now = old.ServiceDeadlineMs - 1;
                gateway.Pump();
                Assert(owner.Status.ServiceSessionId == old.ServiceSessionId && character.Player == player && character.Account.Connection == connection,
                    name + " old session and role still live at deadline minus 1ms");
                var replacement = Register();
                Assert(Send(replacement).Code == Codes.ServiceOccupied, name + " replacement cannot take over before deadline");
                Assert(SEnvir.BotCheckpoint() && owner.Status.ServiceSessionId == old.ServiceSessionId,
                    name + " checkpoint does not unregister the old process");
                now = old.ServiceDeadlineMs;
                gateway.Pump(); // The first tick at the deadline; no Unregister or process disposal has happened.
                Assert(owner.Status.ServiceState == "Expired" && owner.Status.ServiceSessionId == null &&
                    character.Player == null && character.Account.Connection == null && !connection.Connected && connection.Player == null &&
                    player.Node == null && player.CurrentCell == null && player.CurrentMap == null &&
                    !SEnvir.Players.Contains(player) && !SEnvir.ActiveObjects.Contains(player) && !SEnvir.Objects.Contains(player) &&
                    adapter.Observe(character.Index).State == "Offline", name + " first tick at deadline clears old session, connection and role");
                Assert(Send(OwnedBy(identity, old, "Heartbeat")).Code == Codes.SessionExpired &&
                    Send(OwnedBy(identity, old, "RenewLease", roleLease)).Code == Codes.SessionExpired,
                    name + " late heartbeat and renewal cannot resurrect the old session");
                replacement = Register();
                var next = Send(replacement);
                Assert(next.Code == Codes.Ok && next.ServiceSessionId != old.ServiceSessionId, name + " clean takeover gets a new session");
                var nextLease = Send(OwnedBy(replacement, next, "Acquire")).Lease;
                Assert(nextLease != null && nextLease.Generation > roleLease.Generation && nextLease.FencingToken != roleLease.FencingToken &&
                    Send(despawn).Code == Codes.SessionExpired, name + " replacement receives a fresh fence and rejects old commands");
            }
        }
        finally { adapter.Shutdown(); }
    }

    static void TeardownRegression()
    {
        var failures = new List<Exception>();
        foreach (var test in new[] { (Name: "expiry-direct", Proxy: false, Deadline: false),
                                     (Name: "expiry-proxied", Proxy: true, Deadline: false),
                                     (Name: "session-cleanup", Proxy: true, Deadline: true) })
        {
            try { TeardownCase(test.Name, test.Proxy, test.Deadline); }
            catch (Exception ex) { failures.Add(new Exception(test.Name, ex)); }
        }
        if (failures.Count != 0) throw new AggregateException("Teardown regression failed", failures);
    }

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
