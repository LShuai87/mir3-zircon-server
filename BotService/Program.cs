using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using BotContracts;
using BotDiagnostics;

namespace BotService
{
    internal static partial class Program
    {
        static readonly ManualResetEvent Quit = new ManualResetEvent(false);
        static readonly AutoResetEvent InputReady = new AutoResetEvent(false);
        static readonly WaitHandle[] LoopSignals = { Quit, InputReady };
        sealed class Activation
        {
            internal BotConfiguration Configuration;
            internal string Path, Digest;
        }
        static Activation pendingActivation;
        static long nextActivationQuery;
        static string endpoint, token, identity, process = Guid.NewGuid().ToString("N");
        static Response active;
        static BotConfiguration configuration;
        static string configurationPath, configurationDigest;
        static readonly Dictionary<long, LeaseView> Leases = new Dictionary<long, LeaseView>();
        static readonly Dictionary<string, long> Sequences = new Dictionary<string, long>();
        static readonly System.Diagnostics.Stopwatch uptime = System.Diagnostics.Stopwatch.StartNew();
        static long nextHeartbeat;
        static readonly Dictionary<string,long> nextRenewal = new Dictionary<string,long>();
        static int Main(string[] args)
        {
            try
            {
                endpoint = ConfigurationManager.AppSettings["Endpoint"] ?? "http://127.0.0.1:7081/bot/v1/";
                identity = ConfigurationManager.AppSettings["ServiceId"] ?? "local-bots";
                token = Environment.GetEnvironmentVariable(ConfigurationManager.AppSettings["TokenEnvironment"] ?? "ZIRCON_BOT_TOKEN");
                configurationPath = ConfigurationManager.AppSettings["ConfigurationPath"] ?? "bots.json";
                if (File.Exists(configurationPath)) configuration = Configuration.ConfigurationFile.Read(configurationPath);
                Uri uri;
                if (!Uri.TryCreate(endpoint, UriKind.Absolute, out uri) || uri.Scheme != "http" || uri.Host != "127.0.0.1" || uri.AbsolutePath != "/bot/v1/")
                    throw new ArgumentException("A0 endpoint must be http://127.0.0.1:<port>/bot/v1/.");
                if (string.IsNullOrWhiteSpace(token) || token.Length < 32 || token.Length > 256) throw new ArgumentException("Set the configured token environment variable (32..256 characters).");
                Console.CancelKeyPress += (s, e) => { e.Cancel = true; Quit.Set(); };
                if (Array.IndexOf(args, "--probe") >= 0)
                {
                    try { var probe = Send(null); Show(probe); return probe.Code == Codes.Ok ? 0 : 3; }
                    catch (WebException) { Console.WriteLine("NotConnected: game server unavailable."); return 2; }
                }
                var input = new System.Collections.Concurrent.ConcurrentQueue<string>();
                new Thread(() => { string line; while ((line = Console.ReadLine()) != null) { input.Enqueue(line); InputReady.Set(); if (line == "quit") return; } }) { IsBackground = true }.Start();
                Console.WriteLine("BotService starting; gameplay: run ID, stop ID, bots, plan-start KEY [COUNT], plan-stop KEY, plans, stop-all; commands: status, list, preflight [PATH], reload [PATH], provision KEY, pause ID, resume ID, acquire ID, renew ID, release ID, spawn ID, despawn ID, inspect ID, observe ID, results ID, quit.");
                Request registration = NewRegistration();
                int failures = 0;
                while (!Quit.WaitOne(0))
                {
                    long iterationStarted = uptime.ElapsedMilliseconds;
                    BotRuntimeTrace.Event("service-loop");
                    try
                    {
                        if (active == null)
                        {
                            Response response = Send(registration); registration.RegistrationRetry = true;
                            if (response.Code == Codes.Ok)
                            { active = response; Leases.Clear(); Sequences.Clear(); Brains.Clear(); Batches.Clear(); PendingGameplayStarts.Clear(); pendingActivation = null; nextRenewal.Clear(); nextHeartbeat = 0; failures = 0; Console.WriteLine("Registered: " + active.ServerRunId + " / " + active.ServiceSessionId); configurationDigest = null; ListBindings(); }
                            else
                            {
                                Console.WriteLine("Registration: " + response.Code);
                                if (response.Code == Codes.SessionExpired) registration = NewRegistration();
                                else if (response.Code == Codes.RegistrationUnknown)
                                {
                                    // Lost cache: reconcile occupancy. Never replace an unresolved active controller.
                                    var status = Send(null);
                                    if (status.ServiceState != "Active") registration = NewRegistration();
                                }
                                else if (response.Code == Codes.Unauthorized || response.Code == Codes.Forbidden || response.Code == Codes.VersionMismatch || response.Code == Codes.Conflict) return 3;
                            }
                        }
                        else
                        {
                            var heartbeat = active;
                            if (uptime.ElapsedMilliseconds >= nextHeartbeat) { heartbeat = Send(SessionRequest("Heartbeat")); if (heartbeat.Code == Codes.Ok) nextHeartbeat = uptime.ElapsedMilliseconds + 2000; }
                            if (heartbeat.Code == Codes.SessionExpired || heartbeat.Code == Codes.Ok &&
                                (heartbeat.ServerRunId != active.ServerRunId || heartbeat.ServiceSessionId != active.ServiceSessionId))
                            { Console.WriteLine("Session lost: " + heartbeat.Code); active = null; Leases.Clear(); Sequences.Clear(); Brains.Clear(); Batches.Clear(); PendingGameplayStarts.Clear(); pendingActivation = null; nextRenewal.Clear(); nextHeartbeat = 0; registration = NewRegistration(); continue; }
                            if (heartbeat.Code == Codes.Unauthorized || heartbeat.Code == Codes.Forbidden) return 3;
                            if (heartbeat.Code != Codes.Ok)
                                throw new WebException("Heartbeat outcome uncertain: " + heartbeat.Code, WebExceptionStatus.ReceiveFailure);
                            failures = 0;
                            // Heartbeat and role renewal are separate requests with independent deadlines.
                            int renewalBudget = 8;
                            foreach (long roleId in new List<long>(Leases.Keys))
                            {
                                var lease = Leases[roleId]; long due;
                                if (nextRenewal.TryGetValue(lease.FencingToken, out due) && uptime.ElapsedMilliseconds < due) continue;
                                if (renewalBudget-- <= 0) break;
                                var renew = SessionRequest("RenewLease"); renew.CharacterId = roleId;
                                renew.Generation = lease.Generation; renew.FencingToken = lease.FencingToken;
                                var renewed = Send(renew);
                                if (renewed.Code == Codes.Ok && renewed.Lease != null) { Leases[roleId] = renewed.Lease; nextRenewal[lease.FencingToken] = uptime.ElapsedMilliseconds + 3000; }
                                else if (renewed.Code == Codes.LeaseExpired)
                                { SuppressBatchRole(roleId); Brains.Remove(roleId); Leases.Remove(roleId); Sequences.Remove(lease.FencingToken); nextRenewal.Remove(lease.FencingToken); Console.WriteLine("Lease lost: " + roleId); }
                            }
                            TickActivation();
                            string line;
                            long commandSlice = uptime.ElapsedMilliseconds;
                            for (int i = 0; i < 8 && uptime.ElapsedMilliseconds - commandSlice < 250 && input.TryDequeue(out line); i++)
                            {
                                try { Operate(line); }
                                catch (Exception ex) when (ex is ArgumentException || ex is IOException) { Console.WriteLine("Configuration/command rejected: " + ex.Message); }
                            }
                            TickBatches();
                            TickGameplayStarts();
                            TickBrains();
                            if (Array.IndexOf(args, "--once") >= 0) Quit.Set();
                        }
                    }
                    catch (WebException ex)
                    {
                        // First register may have succeeded despite a lost HTTP response.
                        registration.RegistrationRetry = true;
                        failures = Math.Min(failures + 1, 4);
                        Console.WriteLine("NotConnected: " + ex.Status + "; retaining registration/session identity for reconciliation.");
                        if (ex.Response is HttpWebResponse && (((HttpWebResponse)ex.Response).StatusCode == HttpStatusCode.Unauthorized || ((HttpWebResponse)ex.Response).StatusCode == HttpStatusCode.Forbidden)) return 3;
                    }
                    catch (InvalidOperationException ex) { Console.WriteLine(ex.Message); }
                    int delay = GameplayCadence.Delay(Leases.Count > 0 || PendingGameplayStarts.Count > 0 ||
                        Batches.Count > 0 || pendingActivation != null || !input.IsEmpty, failures,
                        uptime.ElapsedMilliseconds - iterationStarted, active != null);
                    WaitHandle.WaitAny(LoopSignals, delay);
                }
                if (active != null) { try { Show(Send(SessionRequest("Unregister"))); } catch (WebException) { Console.WriteLine("Exit without acknowledgement; server deadline will revoke control."); } }
                return 0;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is ConfigurationErrorsException || ex is IOException)
            { Console.Error.WriteLine("BotService configuration/error: " + ex.Message); return 1; }
        }
        static Request NewRegistration() { return new Request { Operation = "Register", ServiceId = identity, ProcessInstanceId = process, RegistrationRequestId = Guid.NewGuid().ToString("N") }; }
        static Request SessionRequest(string operation)
        {
            return new Request { Operation = operation, ServiceId = identity, ProcessInstanceId = process,
                ServerRunId = active.ServerRunId, ServiceSessionId = active.ServiceSessionId };
        }
        static void Operate(string line)
        {
            line = line.Trim();
            if (BatchCommand(line) || GameplayCommand(line) || ManagementCommand(line)) return;
            if (line == "quit") { Quit.Set(); return; }
            if (line == "status") { Show(Send(null)); return; }
            string[] parts = line.Split(' '); long id;
            if (parts.Length != 2 || !long.TryParse(parts[1], out id)) { Console.WriteLine("Expected: command characterId"); return; }
            string operation;
            switch (parts[0])
            {
                case "acquire": operation = "Acquire"; break;
                case "renew": operation = "RenewLease"; break;
                case "release": PendingGameplayStarts.Remove(id); operation = "Release"; break;
                case "inspect":
                case "spawn":
                case "despawn": operation = "Command"; break;
                case "observe": operation = "Observe"; break;
                case "results": operation = "Results"; break;
                default: Console.WriteLine("Unknown command."); return;
            }
            if (operation == "Command" && Brains.ContainsKey(id)) throw new ArgumentException("Stop gameplay before issuing manual role commands.");
            var request = SessionRequest(operation); request.CharacterId = id;
            if (operation != "Acquire" && operation != "Observe")
            {
                LeaseView lease;
                if (!Leases.TryGetValue(id, out lease)) { Console.WriteLine("Acquire a lease first."); return; }
                request.Generation = lease.Generation; request.FencingToken = lease.FencingToken;
            }
            if (operation == "Observe") request.CharacterIds = new[] { id };
            if (operation == "Command") { long sequence; Sequences.TryGetValue(request.FencingToken, out sequence); request.CommandSeq = sequence + 1; Sequences[request.FencingToken] = request.CommandSeq; request.CommandId = Protocol.CommandId(request.FencingToken, request.CommandSeq); request.Action = parts[0] == "spawn" ? "Spawn" : parts[0] == "despawn" ? "Despawn" : "Inspect"; Console.WriteLine("CommandId: " + request.CommandId); }
            ExecuteRoleRequest(request, id);
        }
        static Response ExecuteRoleRequest(Request request, long id)
        {
            string operation = request.Operation;
            var response = Send(request); Show(response);
            LeaseView previous;
            if (Leases.TryGetValue(id, out previous) && (operation == "Release" && response.Code == Codes.Ok || response.Code == Codes.LeaseExpired || response.Lease != null && response.Lease.FencingToken != previous.FencingToken)) { Sequences.Remove(previous.FencingToken); nextRenewal.Remove(previous.FencingToken); }
            if (response.Lease != null && response.Code == Codes.Ok) Leases[id] = response.Lease;
            if (operation == "Release" && response.Code == Codes.Ok || response.Code == Codes.LeaseExpired) { Leases.Remove(id); Brains.Remove(id); }
            return response;
        }
        static void ListBindings()
        {
            long cursor = 0;
            for (int page = 0; page < 3; page++)
            {
                var request = SessionRequest("List"); request.AfterCursor = cursor;
                var response = Send(request); Show(response);
                if (response.Code != Codes.Ok || !response.HistoryTruncated || response.Cursor <= cursor) return;
                cursor = response.Cursor;
            }
        }
        static bool ManagementCommand(string line)
        {
            if (line == "list") { ListBindings(); return true; }
            var split = line.IndexOf(' '); var verb = split < 0 ? line : line.Substring(0, split);
            var argument = split < 0 ? "" : line.Substring(split + 1).Trim();
            if (verb == "preflight" || verb == "reload")
            {
                if (verb == "reload" && (Batches.Count > 0 || PendingGameplayStarts.Count > 0)) throw new ArgumentException("Stop plans and wait for their roles to release; cancel pending runs before reload.");
                var selectedPath = argument.Length == 0 ? configurationPath : argument;
                var candidate = Configuration.ConfigurationFile.Read(selectedPath);
                var request = SessionRequest("Preflight"); request.Configuration = candidate;
                var preflight = Send(request); Show(preflight);
                if (preflight.Code != Codes.Ok || verb == "preflight") return true;
                if (pendingActivation != null && pendingActivation.Digest != preflight.ConfigurationDigest)
                    throw new ArgumentException("Retry the same pending configuration before activating a different digest.");
                request.Operation = "ActivateConfiguration"; request.ConfigurationDigest = preflight.ConfigurationDigest;
                // Save intent before I/O. Only an explicit same-digest reload can retry an uncertain activation.
                pendingActivation = new Activation { Configuration = candidate, Path = selectedPath, Digest = preflight.ConfigurationDigest };
                nextActivationQuery = 0;
                var activated = Send(request); Show(activated);
                if (!ConfirmActivation(activated) && activated.Code != Codes.Unknown && activated.Code != Codes.Ok)
                    pendingActivation = null;
                return true;
            }
            if (verb == "provision")
            {
                if (pendingActivation != null || configuration == null || configurationDigest == null) throw new ArgumentException("Run reload PATH and wait for confirmed activation first.");
                var instance = Array.Find(configuration.Instances, x => x.Key == argument);
                if (instance == null) throw new ArgumentException("Unknown instance key.");
                var request = SessionRequest("Provision"); request.InstanceKey = instance.Key; request.ProvisioningRequestId = instance.ProvisioningRequestId;
                request.ConfigurationDigest = configurationDigest;
                Console.WriteLine("ProvisioningRequestId: " + request.ProvisioningRequestId + "; retry this same instance/request after an uncertain response.");
                Show(Send(request)); return true;
            }
            if (verb == "pause" || verb == "resume")
            {
                long id; if (!long.TryParse(argument, out id) || id <= 0) throw new ArgumentException("Expected character ID.");
                if (verb == "pause") PendingGameplayStarts.Remove(id);
                var request = SessionRequest(verb == "pause" ? "Pause" : "Resume"); request.CharacterId = id;
                var response = Send(request); Show(response);
                if (response.Code == Codes.Ok && verb == "pause")
                { SuppressBatchRole(id); Brains.Remove(id); LeaseView lease; if (Leases.TryGetValue(id, out lease)) { Sequences.Remove(lease.FencingToken); nextRenewal.Remove(lease.FencingToken); } Leases.Remove(id); }
                return true;
            }
            return false;
        }
        static bool ConfirmActivation(Response response)
        {
            var pending = pendingActivation;
            // List exposes accepted configuration only after the synchronous checkpoint succeeds.
            if (pending == null || response.Code != Codes.Ok || active == null ||
                response.ServerRunId != active.ServerRunId || response.ServiceSessionId != active.ServiceSessionId ||
                response.ConfigurationDigest != pending.Digest || response.ConfigurationVersion != pending.Configuration.Version) return false;
            configuration = pending.Configuration; configurationPath = pending.Path; configurationDigest = pending.Digest;
            pendingActivation = null;
            Console.WriteLine("Configuration active: " + configuration.Version + " / " + configurationDigest);
            return true;
        }
        static void TickActivation()
        {
            if (pendingActivation == null || uptime.ElapsedMilliseconds < nextActivationQuery || GameplayMaintenanceDue()) return;
            nextActivationQuery = uptime.ElapsedMilliseconds + 250;
            ConfirmActivation(Send(SessionRequest("List")));
        }
        static Response Send(Request request)
        {
            string traceId = BotRuntimeTrace.Enabled ? Guid.NewGuid().ToString("N") : null;
            BotRuntimeTrace.Event("client-begin", traceId, request?.Operation, request?.CharacterId ?? 0);
            try
            {
                var response = SendCore(request, traceId);
                BotRuntimeTrace.Event("client-end", traceId, request?.Operation, request?.CharacterId ?? 0, response.Code);
                return response;
            }
            catch (Exception ex)
            {
                BotRuntimeTrace.Event("client-error", traceId, request?.Operation, request?.CharacterId ?? 0, ex is WebException ? ((WebException)ex).Status.ToString() : ex.GetType().Name);
                throw;
            }
        }
        static Response SendCore(Request request, string traceId)
        {
            var http = (HttpWebRequest)WebRequest.Create(endpoint);
            http.Proxy = null; http.AllowAutoRedirect = false; http.Timeout = 4000; http.ReadWriteTimeout = 4000;
            http.Headers["Authorization"] = "Bearer " + token;
            if (traceId != null) http.Headers[BotRuntimeTrace.Header] = traceId;
            http.Method = request == null ? "GET" : "POST";
            if (request != null)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(Protocol.Json().Serialize(request));
                http.ContentType = "application/json"; http.ContentLength = bytes.Length;
                BotRuntimeTrace.Event("client-write-begin", traceId, request.Operation, request.CharacterId);
                using (var stream = http.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
                BotRuntimeTrace.Event("client-write-end", traceId, request.Operation, request.CharacterId);
            }
            BotRuntimeTrace.Event("client-response-begin", traceId, request?.Operation, request?.CharacterId ?? 0);
            WebResponse response;
            try { response = http.GetResponse(); }
            catch (WebException ex) { if (ex.Response == null) throw; response = ex.Response; }
            BotRuntimeTrace.Event("client-response-headers", traceId, request?.Operation, request?.CharacterId ?? 0);
            using (response)
            using (var stream = response.GetResponseStream())
            using (var reader = new StreamReader(stream))
                return ReadResponse(reader);
        }
        static Response ReadResponse(TextReader reader)
        {
            const int MaxResponseCharacters = 65536;
            var buffer = new char[1024];
            var body = new StringBuilder();
            int count;
            while ((count = reader.Read(buffer, 0, Math.Min(buffer.Length, MaxResponseCharacters - body.Length + 1))) > 0)
            {
                if (count > MaxResponseCharacters - body.Length) throw new InvalidOperationException("Gateway response exceeds protocol limit.");
                body.Append(buffer, 0, count);
            }
            try
            {
                var reply = Protocol.Json().Deserialize<Response>(body.ToString());
                if (reply == null || string.IsNullOrEmpty(reply.Code)) throw new ArgumentException("Missing response envelope.");
                return reply;
            }
            catch (ArgumentException ex) { throw new WebException("Incomplete gateway response; retain command identity.", ex, WebExceptionStatus.ReceiveFailure, null); }
        }
        static void Show(Response response) { Console.WriteLine(Protocol.Json().Serialize(response)); }
    }
}
