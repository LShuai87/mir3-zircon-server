using System;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using BotContracts;
using Server.Envir;

namespace Server.Bots
{
    // Construct/Start/Pump/Stop only from EnvirLoop. UI receives immutable JSON snapshots only.
    internal static class BotHost
    {
        sealed class LocalRequest { public string Operation, RunId; public long CharacterId; }
        static readonly ConcurrentQueue<LocalRequest> local = new ConcurrentQueue<LocalRequest>();
        static int localCount;
        static BotGateway gateway;
        static BotCoordinator coordinator;
        static BotWorld world;
        static BotManagement management;
        static Stopwatch clock;
        static long nextSnapshot;
        static string lastLocal;
        static volatile string snapshot;
        public static string SnapshotJson { get { return snapshot; } }
        internal static System.Web.Script.Serialization.JavaScriptSerializer SnapshotCodec()
        { return new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 262144, RecursionLimit = 16 }; }
        public static bool PostLocal(string operation, long id, string runId)
        {
            if (runId == null || Interlocked.Increment(ref localCount) > 64) { if (runId != null) Interlocked.Decrement(ref localCount); return false; }
            local.Enqueue(new LocalRequest { Operation = operation, CharacterId = id, RunId = runId }); return true;
        }
        public static void Start()
        {
            if (!Config.BotGatewayEnabled) return;
            try
            {
                clock = Stopwatch.StartNew(); nextSnapshot = 0;
                var limits = new BotLimits { QueueCapacity = Config.BotQueueCapacity, WorkPerTick = Config.BotWorkPerTick,
                    ServiceTimeoutMs = Config.BotServiceTimeoutMs, LeaseTimeoutMs = Config.BotLeaseTimeoutMs };
                management = new BotManagement(BotProvisionPolicy.Load(), SEnvir.BotCheckpoint);
                coordinator = new BotCoordinator(Config.BotServiceId, () => clock.ElapsedMilliseconds, world = new BotWorld(), limits, management);
                gateway = new BotGateway(Config.BotGatewayPrefix, Environment.GetEnvironmentVariable(Config.BotTokenEnvironment), Config.BotServiceId, coordinator, limits, clock, message => SEnvir.Log(message));
                gateway.Start(); coordinator.Ready(); Publish();
                SEnvir.Log("BotGateway ready: " + Config.BotGatewayPrefix);
            }
            catch (Exception ex)
            {
                if (gateway != null) { gateway.Dispose(); gateway = null; }
                coordinator = null; world = null; management = null; snapshot = null;
                SEnvir.Log("BotGateway disabled: " + ex.GetType().Name + ": " + ex.Message);
            }
        }
        // Called on the game thread; UI reads only the serialized result.
        internal static PopulationView CountPopulation()
        {
            var value = new PopulationView();
            foreach (var player in SEnvir.Players)
            {
                if (player.Connection?.IsInternal == true) value.BotPlayers++;
                else value.HumanPlayers++;
            }
            value.Observers = SEnvir.Connections.Count(c => c.Connected && c.Stage == GameStage.Observer);
            return value;
        }
        static void Publish()
        {
            if (coordinator == null || management == null || clock.ElapsedMilliseconds < nextSnapshot) return;
            nextSnapshot = clock.ElapsedMilliseconds + 500;
            var value = Protocol.Json().Deserialize<Response>(Protocol.Json().Serialize(coordinator.Status));
            value.Bindings = SEnvir.BotCharacterInfoList.Binding.Take(64).Select(b => management.View(b)).ToArray();
            foreach (var b in value.Bindings) if (b.CharacterId > 0) world.Enrich(b);
            value.Population = CountPopulation();
            value.Message = "Leases=" + coordinator.ActiveLeaseCount + " HTTP queue=" + (gateway?.QueueDepth ?? 0) + " Local queue=" + localCount + "; " + lastLocal;
            snapshot = SnapshotCodec().Serialize(value);
        }
        public static void Pump()
        {
            LocalRequest request;
            for (int n = 0; n < 16 && local.TryDequeue(out request); n++)
            {
                Interlocked.Decrement(ref localCount);
                if (coordinator == null || request.RunId != coordinator.ServerRunId) { lastLocal = "Rejected stale local request."; continue; }
                var result = management.Local(request.Operation, request.CharacterId);
                if (result.Code == Codes.Ok && (request.Operation == "Pause" || request.Operation == "Revoke" || request.Operation == "Emergency"))
                    coordinator.RevokeRole(request.CharacterId);
                lastLocal = request.Operation + " " + request.CharacterId + ": " + result.Code + " " + result.Message;
            }
            if (!Config.BotGatewayEnabled)
            {
                gateway?.Dispose(); gateway = null;
                coordinator?.Drain();
            }
            else if (gateway != null) gateway.Pump();
            else coordinator?.Drain(); // Listener stays closed until server restart; cleanup keeps advancing.
            Publish();
        }
        public static void BeginDrain() { coordinator?.BeginDrain(); }
        public static void Stop()
        {
            gateway?.Dispose(); gateway = null;
            world?.Shutdown();
            coordinator?.Tick(); coordinator = null; world = null; management = null; snapshot = null;
            LocalRequest request; while (local.TryDequeue(out request)) Interlocked.Decrement(ref localCount);
        }
    }
}
