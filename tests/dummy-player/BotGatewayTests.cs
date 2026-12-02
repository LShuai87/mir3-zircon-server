using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BotContracts;
using Server.Bots;

internal static class BotGatewayTests
{
    sealed class World : IBotWorld
    {
        readonly int owner = Thread.CurrentThread.ManagedThreadId;
        public int Observed, Cleaned;
        public bool CleanupReady = true;
        void Check() { Assert(Thread.CurrentThread.ManagedThreadId == owner, "world mutation stays on owner thread"); }
        public bool CanControl(long id) { Check(); return id == 1 || id == 2; }
        public Observation Observe(long id) { Check(); Observed++; return new Observation { CharacterId = id, State = "FixtureWarrior", Revision = Observed }; }
        public bool Spawn(long id) { Check(); return CanControl(id); }
        public bool Cleanup(long id) { Check(); Cleaned++; return CleanupReady; }
    }
    static int checks;
    static string clientExecutable;
    static void Assert(bool condition, string text) { if (!condition) throw new Exception("FAIL: " + text); checks++; }
    static string Id() { return Guid.NewGuid().ToString("N"); }
    static Request Registration() { return new Request { Operation = "Register", ServiceId = "test", ProcessInstanceId = Id(), RegistrationRequestId = Id() }; }
    static Request Owned(Request registration, Response session, string operation, LeaseView lease = null)
    {
        return new Request { Operation = operation, ServiceId = "test", ProcessInstanceId = registration.ProcessInstanceId,
            ServerRunId = session.ServerRunId, ServiceSessionId = session.ServiceSessionId,
            CharacterId = lease == null ? 1 : lease.CharacterId, Generation = lease == null ? 0 : lease.Generation, FencingToken = lease == null ? null : lease.FencingToken };
    }
    static int Main(string[] args)
    {
        clientExecutable = args.Length > 0 ? args[0] : null;
        try { if (clientExecutable != null) ClientResponses(); Core(); Http(); Console.WriteLine("PASS: " + checks + " assertions; isolated in-memory world, no game database or game listener opened."); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    sealed class FragmentedResponse : StringReader
    {
        internal int MaxBufferLength, CharactersRead;
        internal FragmentedResponse(string body) : base(body) { }
        public override int Read(char[] buffer, int index, int count)
        {
            MaxBufferLength = Math.Max(MaxBufferLength, buffer.Length);
            int read = base.Read(buffer, index, Math.Min(count, 173));
            CharactersRead += read;
            return read;
        }
    }
    static void ClientResponses()
    {
        var program = Assembly.LoadFrom(clientExecutable).GetType("BotService.Program", true);
        var read = (Func<TextReader, object>)Delegate.CreateDelegate(typeof(Func<TextReader, object>),
            program.GetMethod("ReadResponse", BindingFlags.Static | BindingFlags.NonPublic));
        const string small = "{\"Code\":\"Ok\",\"Message\":\"test\"}";
        var response = new FragmentedResponse(small);
        var reply = read(response);
        Assert((string)reply.GetType().GetProperty("Code").GetValue(reply) == Codes.Ok, "client reads ordinary response");
        string unicode = "\u4e2d\U0001F600";
        const string prefix = "{\"Code\":\"Ok\",\"Message\":\"";
        string message = new string('x', 65536 - prefix.Length - unicode.Length - 2) + unicode;
        string limit = prefix + message + "\"}";
        var exactLimit = new FragmentedResponse(limit);
        reply = read(exactLimit);
        Assert(limit.Length == 65536 && exactLimit.CharactersRead == 65536 &&
            (string)reply.GetType().GetProperty("Message").GetValue(reply) == message, "fragmented response at UTF-16 limit retains its full body");
        foreach (string excess in new[] { " ", new string(' ', 65536) })
        {
            var oversized = new FragmentedResponse(limit + excess);
            bool rejected = false;
            try { read(oversized); }
            catch (InvalidOperationException ex) { rejected = ex.Message == "Gateway response exceeds protocol limit."; }
            Assert(rejected && oversized.CharactersRead == 65537, "client rejects oversized response without consuming the remainder");
        }
        foreach (string invalid in new[] { "", "null", "{}", "{\"Code\":\"\"}", "{\"Code\":\"Ok", small + " rubbish" })
        {
            bool receiveFailure = false;
            try { read(new FragmentedResponse(invalid)); }
            catch (WebException ex) { receiveFailure = ex.Status == WebExceptionStatus.ReceiveFailure; }
            Assert(receiveFailure, "client classifies invalid or missing response envelope as ReceiveFailure");
        }
        AppDomain.MonitoringIsEnabled = true;
        for (int i = 0; i < 32; i++) read(new StringReader(small));
        long before = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
        const int samples = 512;
        for (int i = 0; i < samples; i++) read(new StringReader(small));
        long bytes = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - before;
        Console.WriteLine("Client response allocation sample: " + bytes + " managed bytes / " + samples +
            " small responses; supplied read buffer " + response.MaxBufferLength + " chars.");
        Assert(response.MaxBufferLength <= 4096 && exactLimit.MaxBufferLength <= 4096,
            "client does not allocate a protocol-limit-sized array as the response read buffer");
    }
    static void Core()
    {
        long now = 0; var world = new World();
        var options = new BotLimits { ServiceTimeoutMs = 1000, LeaseTimeoutMs = 500, RegistrationRetentionMs = 1000, ResultCapacity = 2 };
        var core = new BotCoordinator("test", () => now, world, options);
        var registration = Registration();
        Assert(core.Execute(registration).Code == Codes.NotReady, "startup NotReady"); core.Ready();
        var session = core.Execute(registration); Assert(session.Code == Codes.Ok, "register");
        now = 40; registration.RegistrationRetry = true;
        var retried = core.Execute(registration); Assert(retried.ServiceSessionId == session.ServiceSessionId && retried.ServiceDeadlineMs == 1000, "lost registration response retains session and does not renew");
        registration.Payload = "changed"; Assert(core.Execute(registration).Code == Codes.Conflict, "registration immutable payload"); registration.Payload = null;
        var unknown = Registration(); unknown.RegistrationRetry = true; Assert(core.Execute(unknown).Code == Codes.RegistrationUnknown, "unknown retry cannot register");
        Assert(core.Execute(Registration()).Code == Codes.ServiceOccupied, "second process cannot replace owner");
        var acquire = Owned(registration, session, "Acquire");
        var lease = core.Execute(acquire).Lease;
        Assert(lease != null && core.Execute(acquire).Lease.Generation == lease.Generation, "acquire retry idempotent");
        var command = Owned(registration, session, "Command", lease); command.CommandSeq = 1; command.CommandId = Protocol.CommandId(lease.FencingToken, 1); command.Action = "Inspect";
        var first = core.Execute(command); int observations = world.Observed;
        Assert(first.Results[0].State == "Succeeded", "inspect result terminal");
        Assert(core.Execute(command).Results[0].Cursor == first.Results[0].Cursor && observations == world.Observed, "same command executes once");
        command.Payload = "different"; Assert(core.Execute(command).Code == Codes.Conflict, "changed command payload conflicts"); command.Payload = null;
        for (int i = 2; i <= 3; i++) { command.CommandSeq = i; command.CommandId = Protocol.CommandId(lease.FencingToken, i); core.Execute(command); }
        command.CommandSeq = 1; command.CommandId = Protocol.CommandId(lease.FencingToken, 1);
        Assert(core.Execute(command).Code == Codes.Unknown, "evicted result sequence cannot execute again");
        command.CommandSeq = 4; Assert(core.Execute(command).Code == Codes.Invalid, "evicted command ID cannot bind new sequence");
        command.CommandId = Protocol.CommandId(lease.FencingToken, 4); command.Action = "NpcSell";
        Assert(core.Execute(command).Results[0].Code == Codes.Unsupported, "asset operation has no unchecked executor");
        var results = Owned(registration, session, "Results", lease);
        results.CommandIds = new[] { Protocol.CommandId(lease.FencingToken, 1) };
        Assert(core.Execute(results).Results[0].Code == Codes.Unknown, "evicted result reconciles as unknown");
        results.CommandIds = null; Assert(core.Execute(results).HistoryTruncated, "poll flags truncated history");
        now = 400; Assert(core.Execute(Owned(registration, session, "Heartbeat")).Code == Codes.Ok, "service heartbeat");
        now = 540; Assert(core.Execute(Owned(registration, session, "RenewLease", lease)).Code == Codes.LeaseExpired, "service heartbeat does not renew role");
        Assert(world.Cleaned > 0, "lease expiry invokes cleanup");
        var nextLease = core.Execute(acquire).Lease; Assert(nextLease.Generation > lease.Generation, "new acquisition advances fencing generation");
        Assert(core.Execute(Owned(registration, session, "RenewLease", lease)).Code == Codes.LeaseExpired, "old fence rejected");
        now = 1400; Assert(core.Execute(Owned(registration, session, "Heartbeat")).Code == Codes.SessionExpired, "late heartbeat cannot resurrect session");
        Assert(core.Execute(Owned(registration, session, "RenewLease", nextLease)).Code == Codes.SessionExpired, "role renew cannot resurrect service");
        Assert(core.Execute(registration).Code == Codes.SessionExpired, "expired registration result cannot revive");
        var newRegistration = Registration(); var newSession = core.Execute(newRegistration); Assert(newSession.Code == Codes.Ok, "expiry releases service occupancy");
        var newLease = core.Execute(Owned(newRegistration, newSession, "Acquire")).Lease;
        world.CleanupReady = false; core.Revoke(); core.Tick(); Assert(core.Execute(Registration()).Code == Codes.ServiceOccupied, "cleanup safe point blocks new controller");
        world.CleanupReady = true; core.Tick(); var empty = Registration(); var emptySession = core.Execute(empty); Assert(emptySession.Code == Codes.Ok, "cleanup completion allows controller");
        now += 1000; core.Tick(); Assert(core.Execute(Registration()).Code == Codes.Ok, "zero-role controller still expires");
        now += 1001; core.Tick(); newRegistration.RegistrationRetry = true; Assert(core.Execute(newRegistration).Code == Codes.RegistrationUnknown, "evicted registration retry does not create session");
        // Distinct restart identity, no state persisted across process crash.
        var restart = new BotCoordinator("test", () => now, world, options); restart.Ready();
        Assert(restart.ServerRunId != core.ServerRunId, "server restart changes run identity");
        Assert(restart.Execute(Owned(empty, emptySession, "Heartbeat")).Code == Codes.SessionExpired, "old run rejected");
        bool rejected = Task.Run(() => { try { restart.Tick(); return false; } catch (InvalidOperationException) { return true; } }).Result;
        Assert(rejected, "wrong-thread mutation rejected");
        restart.Drain(); Assert(restart.Execute(Registration()).Code == Codes.Draining, "draining rejects work");
        var bounded = new BotCoordinator("test", () => 0, world, new BotLimits { RegistrationCapacity = 1 }); bounded.Ready(); var one = Registration(); var registered = bounded.Execute(one);
        bounded.Execute(Owned(one, registered, "Unregister")); Assert(bounded.Execute(Registration()).Code == Codes.Busy, "registration cache bound rejects rather than evict active identity");
    }
    static Response Call(string endpoint, Request request, string token = "01234567890123456789012345678901", string raw = null)
    {
        var http = (HttpWebRequest)WebRequest.Create(endpoint); http.Proxy = null; http.Timeout = 5000; http.ReadWriteTimeout = 5000;
        http.Headers["Authorization"] = "Bearer " + token;
        if (request != null || raw != null)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(raw ?? Protocol.Json().Serialize(request)); http.Method = "POST";
            http.ContentType = "application/json"; http.ContentLength = bytes.Length;
            using (var stream = http.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
        }
        HttpWebResponse response;
        try { response = (HttpWebResponse)http.GetResponse(); }
        catch (WebException ex) { if (ex.Response == null) throw; response = (HttpWebResponse)ex.Response; }
        using (response) using (var reader = new StreamReader(response.GetResponseStream())) return Protocol.Json().Deserialize<Response>(reader.ReadToEnd());
    }
    static T Pump<T>(BotGateway gateway, Task<T> task)
    {
        var deadline = Stopwatch.StartNew();
        while (!task.IsCompleted && deadline.ElapsedMilliseconds < 6000) { gateway.Pump(); Thread.Sleep(2); }
        Assert(task.IsCompleted, "HTTP request finishes within bound"); return task.GetAwaiter().GetResult();
    }
    static Process Client(string executable, string arguments, string token)
    {
        var start = new ProcessStartInfo(executable, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.EnvironmentVariables["ZIRCON_BOT_TOKEN"] = token;
        return Process.Start(start);
    }
    static void Http()
    {
        var socket = new TcpListener(IPAddress.Loopback, 0); socket.Start(); int port = ((IPEndPoint)socket.LocalEndpoint).Port; socket.Stop();
        string endpoint = "http://127.0.0.1:" + port + "/bot/v1/";
        var clock = Stopwatch.StartNew(); var world = new World(); var limits = new BotLimits { QueueCapacity = 1 };
        var core = new BotCoordinator("test", () => clock.ElapsedMilliseconds, world, limits);
        using (var gateway = new BotGateway(endpoint, "01234567890123456789012345678901", "test", core, limits, clock))
        {
            gateway.Start();
            Assert(Call(endpoint, null).GatewayState == "NotReady", "HTTP published NotReady"); core.Ready();
            Assert(Call(endpoint, null, "wrong").Code == Codes.Unauthorized, "HTTP bad credential");
            Assert(Call(endpoint, null, raw: "{").Code == Codes.Invalid, "malformed JSON");
            Assert(Call(endpoint, null, raw: "{\"Version\":\"not-a-number\"}").Code == Codes.Invalid, "invalid typed JSON does not crash listener");
            Assert(Call(endpoint, null, raw: new string('x', 65537)).Code == Codes.Invalid, "oversized body rejected");
            var unauthorizedScope = Registration(); unauthorizedScope.ServiceId = "other";
            Assert(Call(endpoint, unauthorizedScope).Code == Codes.Forbidden, "service scope enforced");
            var incompatible = Registration(); incompatible.Version = 999;
            Assert(Call(endpoint, incompatible).Code == Codes.VersionMismatch, "version enforced before queue");
            var registration = Registration(); var session = Pump(gateway, Task.Run(() => Call(endpoint, registration)));
            Assert(session.Code == Codes.Ok, "actual HttpListener registration");
            var acquire = Owned(registration, session, "Acquire"); var acquired = Pump(gateway, Task.Run(() => Call(endpoint, acquire)));
            Assert(acquired.Lease != null, "HTTP work executed via game-thread pump");
            var malformedBatch = Owned(registration, session, "Observe"); malformedBatch.CharacterIds = new long[33];
            Assert(Call(endpoint, malformedBatch).Code == Codes.Invalid, "batch maximum");
            // Hold the game thread: one queued request, the next must fail without growing the queue.
            var held = Task.Run(() => Call(endpoint, Owned(registration, session, "Heartbeat")));
            Thread.Sleep(120);
            var overflow = Task.Run(() => Call(endpoint, Owned(registration, session, "Heartbeat")));
            Assert(overflow.Wait(1500) && overflow.Result.Code == Codes.Busy, "queue full returns Busy");
            Assert(held.Wait(4000) && held.Result.Code == Codes.Busy, "expired unaccepted HTTP work cancelled");
            gateway.Pump();
            var alive = Pump(gateway, Task.Run(() => Call(endpoint, Owned(registration, session, "Heartbeat")))); Assert(alive.Code == Codes.Ok, "listener survives malformed input and overflow");
            core.Drain(); var drained = Pump(gateway, Task.Run(() => Call(endpoint, Registration()))); Assert(drained.Code == Codes.Draining, "HTTP draining");
        }
        // Prefix ACL and socket released: can restart on exact endpoint.
        var fresh = new BotCoordinator("test", () => clock.ElapsedMilliseconds, world, limits);
        using (var reopened = new BotGateway(endpoint, "01234567890123456789012345678901", "test", fresh, limits, clock))
        {
            reopened.Start(); Assert(Call(endpoint, null).GatewayState == "NotReady", "listener restarts on same endpoint");
            fresh.Ready(); fresh.Tick();
            if (clientExecutable != null)
            {
                string clientRoot = Path.Combine(Path.GetDirectoryName(typeof(BotGatewayTests).Assembly.Location), "client"); Directory.CreateDirectory(clientRoot);
                foreach (string file in new[] { "BotService.exe", "BotContracts.dll" }) File.Copy(Path.Combine(Path.GetDirectoryName(clientExecutable), file), Path.Combine(clientRoot, file), true);
                string local = Path.Combine(clientRoot, "BotService.exe");
                File.WriteAllText(local + ".config", "<configuration><appSettings><add key='Endpoint' value='" + endpoint + "'/><add key='ServiceId' value='test'/></appSettings></configuration>");
                using (var client = Client(local, "--once", "01234567890123456789012345678901"))
                {
                    var timer = Stopwatch.StartNew();
                    while (!client.HasExited && timer.ElapsedMilliseconds < 10000) { reopened.Pump(); Thread.Sleep(2); }
                    if (!client.HasExited) { client.Kill(); throw new Exception("BotService --once timeout"); }
                    string output = client.StandardOutput.ReadToEnd();
                    Assert(client.ExitCode == 0 && output.Contains("Registered:"), "independent BotService registers, heartbeats and unregisters");
                    Assert(fresh.Status.ServiceState == "Expired", "normal BotService shutdown releases occupancy");
                }
                using (var client = Client(local, "--once", "01234567890123456789012345678901"))
                {
                    bool revoked = false;
                    var timer = Stopwatch.StartNew();
                    while (!client.HasExited && timer.ElapsedMilliseconds < 15000)
                    {
                        reopened.Pump();
                        if (!revoked && fresh.Status.ServiceState == "Active") { fresh.Revoke(); fresh.Tick(); revoked = true; }
                        Thread.Sleep(2);
                    }
                    if (!client.HasExited) { client.Kill(); throw new Exception("BotService reconnect timeout"); }
                    string output = client.StandardOutput.ReadToEnd();
                    Assert(revoked && client.ExitCode == 0 && output.Contains("Session lost:") && output.Split(new[] { "Registered:" }, StringSplitOptions.None).Length == 3,
                        "independent client re-registers after revoked service session");
                    Assert(fresh.Status.ServiceState == "Expired", "reconnected client unregisters on exit");
                }
                using (var client = Client(local, "--once", new string('z', 32)))
                { Assert(client.WaitForExit(5000) && client.ExitCode == 3, "independent client reports authentication failure"); }
            }
        }
        if (clientExecutable != null)
        {
            string local = Path.Combine(Path.GetDirectoryName(typeof(BotGatewayTests).Assembly.Location), "client", "BotService.exe");
            using (var client = Client(local, "--probe", "01234567890123456789012345678901"))
            { Assert(client.WaitForExit(6000) && client.ExitCode == 2 && client.StandardOutput.ReadToEnd().Contains("NotConnected"), "standalone client reports unavailable game server"); }
        }
    }
}
