using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BotContracts;
using BotDiagnostics;

namespace Server.Bots
{
    // Network handlers never receive DBObjects or call the world adapter.
    public sealed class BotGateway : IDisposable
    {
        sealed class Work
        {
            public Request Request;
            public string TraceId;
            public long Deadline;
            public readonly TaskCompletionSource<Response> Done = new TaskCompletionSource<Response>(TaskCreationOptions.RunContinuationsAsynchronously);
            public int Claimed; // 0 queued, 1 game thread, 2 cancelled before execution
        }
        readonly HttpListener listener = new HttpListener();
        readonly ConcurrentQueue<Work> queue = new ConcurrentQueue<Work>();
        readonly SemaphoreSlim handlers = new SemaphoreSlim(16);
        readonly BotCoordinator coordinator;
        readonly BotLimits limits;
        readonly string credential, serviceId;
        readonly Stopwatch clock;
        readonly Action<string> log;
        readonly object admission = new object();
        int queued, stopping;
        long rateSecond;
        int rateCount;
        public BotGateway(string prefix, string secret, string identity, BotCoordinator owner, BotLimits options, Stopwatch monotonicClock, Action<string> logger = null)
        {
            Uri uri;
            if (!Uri.TryCreate(prefix, UriKind.Absolute, out uri) || uri.Scheme != "http" ||
                uri.Host != "127.0.0.1" || uri.AbsolutePath != "/bot/v1/" || uri.Query.Length != 0)
                throw new ArgumentException("A0 requires http://127.0.0.1:<port>/bot/v1/. Remote HTTPS deployment is not validated.");
            if (string.IsNullOrWhiteSpace(secret) || secret.Length < 32 || secret.Length > 256 || secret.IndexOfAny(new[] { '\r', '\n' }) >= 0)
                throw new ArgumentException("Bot credential must contain 32..256 characters.");
            if (string.IsNullOrWhiteSpace(identity) || identity.Length > 64) throw new ArgumentException("Invalid service identity.");
            credential = secret; serviceId = identity; coordinator = owner; limits = options; clock = monotonicClock; log = logger ?? (_ => { });
            listener.Prefixes.Add(prefix);
            listener.TimeoutManager.HeaderWait = TimeSpan.FromSeconds(5);
            listener.TimeoutManager.EntityBody = TimeSpan.FromSeconds(5);
            listener.TimeoutManager.IdleConnection = TimeSpan.FromSeconds(5);
        }
        internal int QueueDepth { get { return Volatile.Read(ref queued); } }
        public void Start() { listener.Start(); Task.Run((Func<Task>)Listen); }
        async Task Listen()
        {
            while (Volatile.Read(ref stopping) == 0)
            {
                HttpListenerContext context;
                try { context = await listener.GetContextAsync().ConfigureAwait(false); }
                catch (HttpListenerException) { break; }
                catch (ObjectDisposedException) { break; }
                if (!handlers.Wait(0)) { Send(context, new Response { Code = Codes.Busy }, 503); continue; }
                _ = Handle(context); // async handler owns the bounded slot through finally
            }
        }
        bool Authorized(string received)
        {
            string expected = "Bearer " + credential;
            if (received == null) return false;
            int difference = received.Length ^ expected.Length;
            for (int i = 0; i < expected.Length; i++) difference |= expected[i] ^ (i < received.Length ? received[i] : 0);
            return difference == 0;
        }
        bool Admit()
        {
            lock (admission)
            {
                long second = clock.ElapsedMilliseconds / 1000;
                if (second != rateSecond) { rateSecond = second; rateCount = 0; }
                return ++rateCount <= 64;
            }
        }
        async Task Handle(HttpListenerContext context)
        {
            string traceId = BotRuntimeTrace.Correlation(context.Request.Headers[BotRuntimeTrace.Header]);
            BotRuntimeTrace.Event("gateway-received", traceId);
            try
            {
                if (!Admit()) { Send(context, new Response { Code = Codes.Busy }, 429); return; }
                if (!Authorized(context.Request.Headers["Authorization"])) { Send(context, new Response { Code = Codes.Unauthorized }, 401); return; }
                if (context.Request.Url.AbsolutePath != "/bot/v1/") { Send(context, new Response { Code = Codes.Invalid }, 404); return; }
                if (context.Request.HttpMethod == "GET") { Send(context, coordinator.Status, 200); return; }
                if (context.Request.HttpMethod != "POST") { Send(context, new Response { Code = Codes.Invalid }, 405); return; }
                if (context.Request.ContentLength64 <= 0 || context.Request.ContentLength64 > 65536 ||
                    context.Request.ContentType == null || !context.Request.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
                { Send(context, new Response { Code = Codes.Invalid }, 400); return; }
                byte[] bytes = new byte[(int)context.Request.ContentLength64];
                var reading = Read(context.Request.InputStream, bytes);
                if (await Task.WhenAny(reading, Task.Delay(3000)).ConfigureAwait(false) != reading)
                { context.Request.InputStream.Close(); Send(context, new Response { Code = Codes.Invalid }, 408); return; }
                await reading.ConfigureAwait(false);
                Request request;
                try { request = Protocol.Json().Deserialize<Request>(new UTF8Encoding(false, true).GetString(bytes)); }
                catch (Exception)
                { Send(context, new Response { Code = Codes.Invalid }, 400); return; }
                if (request == null) { Send(context, new Response { Code = Codes.Invalid }, 400); return; }
                if (request.Version != Protocol.Version) { Send(context, new Response { Code = Codes.VersionMismatch }, 409); return; }
                if (request.ServiceId != serviceId) { Send(context, new Response { Code = Codes.Forbidden }, 403); return; }
                if (request.CharacterIds != null && request.CharacterIds.Length > Protocol.MaxBatch || request.CommandIds != null && request.CommandIds.Length > Protocol.MaxBatch)
                { Send(context, new Response { Code = Codes.Invalid }, 400); return; }
                var status = coordinator.Status;
                if (status.GatewayState != "Ready") { Send(context, new Response { Code = status.GatewayState == "Draining" ? Codes.Draining : Codes.NotReady, GatewayState = status.GatewayState }, 503); return; }
                var work = new Work { Request = request, TraceId = traceId, Deadline = clock.ElapsedMilliseconds + 2000 };
                bool admitted;
                lock (admission)
                {
                    admitted = stopping == 0 && queued < limits.QueueCapacity;
                    if (admitted) { Interlocked.Increment(ref queued); queue.Enqueue(work); }
                }
                if (!admitted) { Send(context, new Response { Code = Codes.Busy }, 503); return; }
                BotRuntimeTrace.Event("gateway-queued", traceId, request.Operation, request.CharacterId);
                if (await Task.WhenAny(work.Done.Task, Task.Delay(2100)).ConfigureAwait(false) != work.Done.Task)
                {
                    bool cancelled = Interlocked.CompareExchange(ref work.Claimed, 2, 0) == 0;
                    BotRuntimeTrace.Event("gateway-expired", traceId, request.Operation, request.CharacterId, cancelled ? "Busy" : "Unknown");
                    Send(context, new Response { Code = cancelled ? Codes.Busy : Codes.Unknown,
                        Message = cancelled ? "Admission expired before game-thread acceptance." : "Query the original operation; outcome is not confirmed." }, 503); return;
                }
                Send(context, await work.Done.Task.ConfigureAwait(false), 200);
            }
            catch (Exception ex)
            { BotRuntimeTrace.Event("gateway-error", traceId, detail: ex.GetType().Name); try { context.Response.Abort(); } catch { } }
            finally { handlers.Release(); }
        }
        static async Task Read(Stream stream, byte[] bytes)
        {
            int offset = 0;
            while (offset < bytes.Length)
            {
                int count = await stream.ReadAsync(bytes, offset, bytes.Length - offset).ConfigureAwait(false);
                if (count == 0) throw new IOException("Incomplete body."); offset += count;
            }
        }
        static void Send(HttpListenerContext context, Response response, int status)
        {
            try
            {
                string traceId = BotRuntimeTrace.Correlation(context.Request.Headers[BotRuntimeTrace.Header]);
                BotRuntimeTrace.Event("gateway-send-begin", traceId, detail: response.Code);
                byte[] bytes = Encoding.UTF8.GetBytes(Protocol.Json().Serialize(response));
                context.Response.StatusCode = status; context.Response.ContentType = "application/json; charset=utf-8";
                context.Response.ContentLength64 = bytes.Length; context.Response.OutputStream.Write(bytes, 0, bytes.Length); context.Response.Close();
                BotRuntimeTrace.Event("gateway-send-end", traceId, detail: response.Code);
            }
            catch (Exception ex) when (ex is HttpListenerException || ex is ObjectDisposedException || ex is IOException) { }
        }
        public void Pump()
        {
            var slice = Stopwatch.StartNew();
            BotRuntimeTrace.Event("gateway-tick-begin");
            coordinator.Tick();
            BotRuntimeTrace.Event("gateway-tick-end");
            if (slice.ElapsedMilliseconds >= 1000) log("Bot gateway slow tick: " + slice.ElapsedMilliseconds + "ms");
            for (int i = 0; i < limits.WorkPerTick; i++)
            {
                Work work;
                if (!queue.TryDequeue(out work)) break;
                Interlocked.Decrement(ref queued);
                if (Interlocked.CompareExchange(ref work.Claimed, 1, 0) != 0) continue;
                if (clock.ElapsedMilliseconds >= work.Deadline) { work.Done.TrySetResult(new Response { Code = Codes.Busy }); continue; }
                slice.Restart();
                BotRuntimeTrace.Event("gateway-execute-begin", work.TraceId, work.Request.Operation, work.Request.CharacterId);
                try { work.Done.TrySetResult(coordinator.Execute(work.Request)); }
                catch (Exception ex)
                {
                    log("Bot gateway " + work.Request.Operation + ": " + ex);
                    work.Done.TrySetResult(new Response { Code = Codes.Unknown, Message = "Game-thread operation failed; observe before retrying." });
                }
                finally
                {
                    BotRuntimeTrace.Event("gateway-execute-end", work.TraceId, work.Request.Operation, work.Request.CharacterId);
                    if (slice.ElapsedMilliseconds >= 1000) log("Bot gateway slow operation: " + work.Request.Operation + "/" + work.Request.Action + " " + slice.ElapsedMilliseconds + "ms");
                }
            }
        }
        public void Dispose()
        {
            lock (admission) { if (stopping != 0) return; stopping = 1; }
            coordinator.Drain();
            Work work;
            while (queue.TryDequeue(out work)) { Interlocked.Decrement(ref queued); work.Done.TrySetResult(new Response { Code = Codes.Draining }); }
            listener.Close();
        }
    }
}
