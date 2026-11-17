using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using BotContracts;

namespace Server.Bots
{
    public interface IBotWorld
    {
        bool CanControl(long characterId);
        Observation Observe(long characterId);
        bool Spawn(long characterId);
        // Return true only after all old interactions/actions have stopped on the game thread.
        bool Cleanup(long characterId);
    }
    public interface IBotGameplayManagement { GameplayPlan Gameplay(long id); }
    public interface IBotGameplayWorld
    {
        bool PrepareGameplaySpawn(long id, GameplayPlan plan);
        void ExecuteGameplay(Request request, CommandResult result, GameplayPlan plan);
        void TickGameplay(long id);
        void CancelGameplay(long id);
    }
    public interface IBotWorldStatus
    {
        Observation Observe(long id, bool details);
        void Enrich(BotBindingView binding);
    }
    public interface IBotManagement
    {
        bool CanControl(long id);
        bool Allows(long id, string action);
        Response Execute(Request request, bool idle);
    }
    public sealed class BotLimits
    {
        public int QueueCapacity = 128, WorkPerTick = 16, MaxLeases = 64, RegistrationCapacity = 128, ResultCapacity = 128;
        public long ServiceTimeoutMs = 10000, LeaseTimeoutMs = 10000, RegistrationRetentionMs = 60000;
        public void Validate()
        {
            if (QueueCapacity < 1 || WorkPerTick < 1 || MaxLeases < 1 || RegistrationCapacity < 1 || ResultCapacity < 1 ||
                ServiceTimeoutMs < 100 || LeaseTimeoutMs < 100 || RegistrationRetentionMs < ServiceTimeoutMs)
                throw new ArgumentException("Invalid bot limits.");
        }
    }
    // All methods except published Status run exclusively on the game thread. Clock is monotonic.
    public sealed class BotCoordinator
    {
        sealed class Registration { public string Digest, Session; public long RetainUntil; }
        sealed class Control
        {
            public LeaseView View; public long HighWater; public long Cursor; public long EvictedCursor;
            public CommandResult PendingDespawn;
            public readonly Dictionary<string, CommandResult> Results = new Dictionary<string, CommandResult>();
            public readonly Queue<string> Order = new Queue<string>();
        }
        readonly Func<long> clock;
        readonly IBotWorld world;
        readonly BotLimits limits;
        readonly IBotManagement management;
        readonly string allowedService;
        readonly Dictionary<string, Registration> registrations = new Dictionary<string, Registration>();
        readonly Dictionary<long, Control> controls = new Dictionary<long, Control>();
        readonly int ownerThread = Thread.CurrentThread.ManagedThreadId;
        string session, process, registrationId;
        long serviceDeadline, generation;
        string state = "NotReady";
        volatile Response published;
        public string ServerRunId { get; } = Guid.NewGuid().ToString("N");
        public Response Status { get { return published; } }
        public BotCoordinator(string serviceId, Func<long> monotonicClock, IBotWorld adapter, BotLimits options, IBotManagement administration = null)
        {
            management = administration; limits = options; limits.Validate(); allowedService = serviceId; clock = monotonicClock; world = adapter;
            Publish();
        }
        void Owner() { if (Thread.CurrentThread.ManagedThreadId != ownerThread) throw new InvalidOperationException("Bot mutation outside game thread."); }
        public void Ready() { Owner(); state = "Ready"; Publish(); }
        public void BeginDrain() { Owner(); state = "Draining"; Revoke(); Publish(); }
        public void Drain() { BeginDrain(); Sweep(); Publish(); }
        // Admin kill switch; only invoke from the game thread (also exposed by configured local disable).
        public void Revoke() { Owner(); session = null; foreach (var c in controls.Values) c.View.State = "Releasing"; }
        int gameplayTurn;
        public void Tick()
        {
            Owner(); Sweep();
            var gameplay = world as IBotGameplayWorld;
            var ids = controls.Where(x => x.Value.View.State == "Active" && x.Value.PendingDespawn == null).Select(x => x.Key).ToArray();
            for (int n = 0; gameplay != null && n < Math.Min(4, ids.Length); n++)
            {
                long id = ids[(gameplayTurn + n) % ids.Length]; var c = controls[id];
                var running = c.Results.Values.Where(r => r.State == "Running").ToArray();
                gameplay.TickGameplay(id);
                foreach (var r in running) if (r.State != "Running") r.Cursor = ++c.Cursor;
            }
            if (ids.Length > 0) gameplayTurn = (gameplayTurn + Math.Min(4, ids.Length)) % ids.Length;
            Publish();
        }
        void Sweep()
        {
            long now = clock();
            if (session != null && now >= serviceDeadline) Revoke();
            foreach (var id in controls.Keys.ToArray())
            {
                var c = controls[id];
                if (now >= c.View.DeadlineMs || management != null && !management.CanControl(id)) c.View.State = "Releasing";
                if (c.View.State == "Releasing")
                { (world as IBotGameplayWorld)?.CancelGameplay(id); if (world.Cleanup(id)) controls.Remove(id); }
                else if (c.View.State == "Active" && c.PendingDespawn != null && world.Cleanup(id))
                {
                    c.PendingDespawn.Observation = ReceiptObservation(id);
                    c.PendingDespawn.State = c.PendingDespawn.Code == Codes.Ok ? "Succeeded" : "Rejected";
                    c.PendingDespawn.Cursor = ++c.Cursor;
                    c.PendingDespawn = null;
                }
            }
            foreach (var id in registrations.Where(x => x.Value.RetainUntil <= now && x.Key != registrationId).Select(x => x.Key).ToArray()) registrations.Remove(id);
        }
        Response Reply(string code, string message = null)
        {
            return new Response { Code = code, Message = message, GatewayState = state, ServerRunId = ServerRunId,
                ServerTimeMs = clock(), ServiceSessionId = session, ServiceDeadlineMs = serviceDeadline,
                ServiceState = session == null ? "Expired" : "Active", Capabilities = new[] { "ServiceSession", "RoleLease", "Inspect", "Spawn", "Despawn", "Results" }.Concat(world is IBotGameplayWorld && management is IBotGameplayManagement ? BotActions.All : new string[0]).Distinct().Concat(management == null ? new string[0] : new[] { "Preflight", "ActivateConfiguration", "List", "Provision", "Pause", "Resume" }).ToArray() };
        }
        void Publish() { published = Reply(Codes.Ok); }
        static bool Id(string id) { Guid value; return Guid.TryParseExact(id, "N", out value); }
        public static string Digest(object value)
        {
            using (var hash = SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(Protocol.Json().Serialize(value))));
        }
        public Response Execute(Request r)
        {
            Owner(); Sweep();
            try { return Dispatch(r); } finally { Publish(); }
        }
        Response Dispatch(Request r)
        {
            if (r == null || r.Version != Protocol.Version) return Reply(Codes.VersionMismatch);
            if (r.ServiceId != allowedService) return Reply(Codes.Forbidden);
            if (state != "Ready") return Reply(state == "Draining" ? Codes.Draining : Codes.NotReady);
            if (r.Operation == "Register") return Register(r);
            if (r.ServerRunId != ServerRunId || session == null || r.ServiceSessionId != session || r.ProcessInstanceId != process)
                return Reply(Codes.SessionExpired);
            if (management != null && new[] { "Preflight", "ActivateConfiguration", "List", "Provision", "Pause", "Resume" }.Contains(r.Operation))
            {
                var managed = management.Execute(r, controls.Count == 0);
                Sweep();
                var response = Reply(managed.Code, managed.Message);
                response.ConfigurationVersion = managed.ConfigurationVersion; response.ConfigurationDigest = managed.ConfigurationDigest;
                response.Binding = managed.Binding; response.Bindings = managed.Bindings; response.Cursor = managed.Cursor; response.HistoryTruncated = managed.HistoryTruncated;
                if (response.Binding != null && response.Binding.CharacterId > 0) { response.Binding.WorldState = ReceiptObservation(response.Binding.CharacterId).State; (world as IBotWorldStatus)?.Enrich(response.Binding); }
                if (response.Bindings != null) foreach (var b in response.Bindings) if (b.CharacterId > 0) { b.WorldState = ReceiptObservation(b.CharacterId).State; (world as IBotWorldStatus)?.Enrich(b); }
                return response;
            }
            switch (r.Operation)
            {
                case "Heartbeat": serviceDeadline = clock() + limits.ServiceTimeoutMs; return Reply(Codes.Ok);
                case "Unregister": Revoke(); Sweep(); return Reply(Codes.Ok);
                case "Acquire":
                    if (r.CharacterId <= 0 || management != null && !management.CanControl(r.CharacterId) || !world.CanControl(r.CharacterId)) return Reply(Codes.RoleNotReady);
                    Control held;
                    if (controls.TryGetValue(r.CharacterId, out held))
                    {
                        if (held.View.State != "Active") return Reply(Codes.Busy);
                        return WithLease(held); // Same active session: response retry never creates another generation.
                    }
                    if (controls.Count >= limits.MaxLeases) return Reply(Codes.Busy);
                    var c = new Control { View = new LeaseView { CharacterId = r.CharacterId, Generation = ++generation,
                        FencingToken = Guid.NewGuid().ToString("N"), DeadlineMs = clock() + limits.LeaseTimeoutMs, State = "Active" } };
                    controls.Add(r.CharacterId, c); return WithLease(c);
                case "Observe":
                    if (r.CharacterIds == null || r.CharacterIds.Length > Protocol.MaxBatch) return Reply(Codes.Invalid);
                    var observed = new List<Observation>(); int observationBytes = 4096;
                    foreach (long id in r.CharacterIds)
                    {
                        Control active;
                        if (!controls.TryGetValue(id, out active) || active.View.State != "Active") return Reply(Codes.LeaseExpired);
                        var observation = world.Observe(id);
                        observationBytes += Protocol.Json().Serialize(observation).Length + 1;
                        if (observationBytes > 60000) return Reply(Codes.Invalid, "Observation exceeds response budget; request fewer roles.");
                        observed.Add(observation);
                    }
                    var observationReply = Reply(Codes.Ok); observationReply.Observations = observed.ToArray();
                    return observationReply;
            }
            Control control;
            if (!controls.TryGetValue(r.CharacterId, out control) || control.View.State != "Active" ||
                r.Generation != control.View.Generation || r.FencingToken != control.View.FencingToken) return Reply(Codes.LeaseExpired);
            switch (r.Operation)
            {
                case "RenewLease": control.View.DeadlineMs = clock() + limits.LeaseTimeoutMs; return WithLease(control);
                case "Release": control.View.State = "Releasing"; Sweep(); return Reply(Codes.Ok);
                case "Command": return Command(r, control);
                case "Results":
                    if (r.AfterCursor < 0 || r.CommandIds != null && (r.CommandIds.Length > Protocol.MaxBatch || r.CommandIds.Any(id => id != null && id.Length > 128))) return Reply(Codes.Invalid);
                    var result = Reply(Codes.Ok);
                    result.Results = r.CommandIds != null ? r.CommandIds.Select(id => id != null && control.Results.ContainsKey(id) ? control.Results[id] :
                        new CommandResult { CommandId = id, State = "Unknown", Code = Codes.Unknown }).ToArray() :
                        control.Results.Values.Where(x => x.Cursor > r.AfterCursor).OrderBy(x => x.Cursor).Take(Protocol.MaxBatch).ToArray();
                    result.Cursor = result.Results.Where(x => x.Cursor > 0).Select(x => x.Cursor).DefaultIfEmpty(r.AfterCursor).Max();
                    result.HistoryTruncated = r.AfterCursor < control.EvictedCursor;
                    return result;
                default: return Reply(Codes.Unsupported);
            }
        }
        Observation ReceiptObservation(long id) { var bot=world as IBotWorldStatus; return bot==null ? world.Observe(id) : bot.Observe(id,false); }
        Response WithLease(Control c)
        {
            var r = Reply(Codes.Ok); var v = c.View;
            r.Lease = new LeaseView { CharacterId = v.CharacterId, Generation = v.Generation, FencingToken = v.FencingToken, DeadlineMs = v.DeadlineMs, State = v.State }; return r;
        }
        Response Register(Request r)
        {
            if (!Id(r.ProcessInstanceId) || !Id(r.RegistrationRequestId)) return Reply(Codes.Invalid);
            var canonical = Protocol.Json().Deserialize<Request>(Protocol.Json().Serialize(r));
            canonical.RegistrationRetry = false;
            string digest = Digest(canonical);
            Registration old;
            if (registrations.TryGetValue(r.RegistrationRequestId, out old))
            {
                if (digest != old.Digest) return Reply(Codes.Conflict);
                var response = Reply(old.Session == session ? Codes.Ok : Codes.SessionExpired);
                response.ServiceSessionId = old.Session;
                response.ServiceState = old.Session == session ? "Active" : "Expired";
                if (old.Session != session) response.ServiceDeadlineMs = 0;
                return response;
            }
            if (r.RegistrationRetry) return Reply(Codes.RegistrationUnknown);
            if (session != null || controls.Count > 0) return Reply(Codes.ServiceOccupied);
            if (registrations.Count >= limits.RegistrationCapacity) return Reply(Codes.Busy);
            session = Guid.NewGuid().ToString("N"); process = r.ProcessInstanceId; registrationId = r.RegistrationRequestId;
            serviceDeadline = clock() + limits.ServiceTimeoutMs;
            registrations.Add(registrationId, new Registration { Digest = digest, Session = session, RetainUntil = clock() + limits.RegistrationRetentionMs });
            return Reply(Codes.Ok);
        }
        internal void RevokeRole(long id)
        { Owner(); Control c; if (controls.TryGetValue(id, out c)) c.View.State = "Releasing"; Sweep(); Publish(); }
        internal int ActiveLeaseCount { get { Owner(); return controls.Count; } }
        void Trim(Control c)
        {
            while (c.Order.Count > limits.ResultCapacity)
            {
                string evicted = c.Order.Dequeue();
                if (c.Results[evicted].State == "Running") { c.Order.Enqueue(evicted); if (c.Results.Values.All(x => x.State == "Running")) break; continue; }
                c.EvictedCursor = Math.Max(c.EvictedCursor, c.Results[evicted].Cursor);
                c.Results.Remove(evicted);
            }
        }
        Response Command(Request r, Control c)
        {
            if (r.CommandId != Protocol.CommandId(r.FencingToken, r.CommandSeq) || r.CommandSeq <= 0 || r.CommandSeq == long.MaxValue || (r.Payload != null && r.Payload.Length > 4096)) return Reply(Codes.Invalid);
            string digest = Digest(new { r.CommandSeq, r.Action, r.Payload, r.Item, r.QuoteDigest });
            CommandResult previous;
            if (c.Results.TryGetValue(r.CommandId, out previous))
            {
                if (previous.Digest != digest) return Reply(Codes.Conflict);
                var replay = Reply(Codes.Ok); replay.Results = new[] { previous }; return replay;
            }
            if (r.CommandSeq <= c.HighWater) return Reply(Codes.Unknown, "Sequence already consumed; observe, never replay an unknown asset operation.");
            // Bounded forward window also prevents a typo from exhausting the sequence space.
            if (r.CommandSeq - c.HighWater > 1024) return Reply(Codes.Invalid);
            c.HighWater = r.CommandSeq;
            var record = new CommandResult { CommandId = r.CommandId, CommandSeq = r.CommandSeq, Digest = digest,
                Cursor = ++c.Cursor, State = "Accepted", Code = Codes.Ok };
            c.Results.Add(r.CommandId, record); c.Order.Enqueue(r.CommandId);
            record.State = "Running";
            if (management != null && !management.Allows(r.CharacterId, r.Action))
            { record.State = "Rejected"; record.Code = Codes.Forbidden; var denied = Reply(Codes.Ok); denied.Results = new[] { record }; Trim(c); return denied; }
            try
            {
                switch (r.Action)
                {
                    case "Inspect":
                        record.Observation = ReceiptObservation(r.CharacterId); record.State = "Succeeded"; break;
                    case "Spawn":
                        if (c.PendingDespawn != null) { record.State = "Rejected"; record.Code = Codes.Busy; break; }
                        var spawnPlan = (management as IBotGameplayManagement)?.Gameplay(r.CharacterId);
                        if (spawnPlan != null && world is IBotGameplayWorld && !((IBotGameplayWorld)world).PrepareGameplaySpawn(r.CharacterId, spawnPlan)) { record.State = "Rejected"; record.Code = Codes.Busy; break; }
                        bool spawned = world.Spawn(r.CharacterId);
                        record.Observation = ReceiptObservation(r.CharacterId);
                        record.State = spawned ? "Succeeded" : "Rejected";
                        record.Code = spawned ? Codes.Ok : Codes.RoleNotReady;
                        if (!spawned && record.Observation.State == "Closing")
                        { record.State = "Running"; c.PendingDespawn = record; }
                        break;
                    case "Despawn":
                        var canceled = c.Results.Values.Where(x => x.State == "Running" && x != record).ToArray();
                        (world as IBotGameplayWorld)?.CancelGameplay(r.CharacterId);
                        foreach (var old in canceled) if (old.State != "Running") old.Cursor = ++c.Cursor;
                        if (c.PendingDespawn != null) { record.State = "Rejected"; record.Code = Codes.Busy; break; }
                        if (world.Cleanup(r.CharacterId))
                        { record.Observation = ReceiptObservation(r.CharacterId); record.State = "Succeeded"; }
                        else { record.Observation = ReceiptObservation(r.CharacterId); c.PendingDespawn = record; }
                        break;
                    default:
                        var gameplay = world as IBotGameplayWorld;
                        var plan = (management as IBotGameplayManagement)?.Gameplay(r.CharacterId);
                        if (gameplay != null && plan != null) gameplay.ExecuteGameplay(r, record, plan);
                        else { record.State = "Rejected"; record.Code = Codes.Unsupported; }
                        break;
                }
            }
            catch { record.State = "Rejected"; record.Code = Codes.NeedsObservation; }
            if (record.Observation != null) record.Observation.Gameplay = null; // Observe carries the bounded gameplay view; receipts stay compact.
            Trim(c);
            var response = Reply(Codes.Ok); response.Results = new[] { record }; return response;
        }
    }
}
