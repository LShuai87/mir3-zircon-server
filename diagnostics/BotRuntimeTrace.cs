using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading;
using BotContracts;

namespace BotDiagnostics
{
    // Opt-in local evidence only. No payloads, credentials or authorization tokens.
    internal static class BotRuntimeTrace
    {
        internal const string Header = "X-Zircon-Bot-Trace";
        const int QueueLimit = 8192;
        const long FileLimit = 16 * 1024 * 1024;
        static readonly ConcurrentQueue<object> entries = new ConcurrentQueue<object>();
        static readonly ManualResetEvent stop = new ManualResetEvent(false);
        static readonly Thread writer;
        static readonly string path;
        static readonly int pid;
        static int queued, dropped, closed;
        internal static readonly bool Enabled;

        static BotRuntimeTrace()
        {
            try
            {
                string directory = Environment.GetEnvironmentVariable("ZIRCON_BOT_TRACE_DIRECTORY");
                if (string.IsNullOrWhiteSpace(directory)) return;
                Directory.CreateDirectory(directory);
                using (var process = Process.GetCurrentProcess()) pid = process.Id;
                path = Path.Combine(directory, "runtime-" + pid + "-" + Guid.NewGuid().ToString("N") + ".jsonl");
                Enabled = true;
                writer = new Thread(WriteLoop) { IsBackground = true, Name = "Bot evidence sampler" };
                AppDomain.CurrentDomain.ProcessExit += (s, e) => { stop.Set(); writer.Join(500); };
                writer.Start();
            }
            catch (Exception) { Enabled = false; }
        }
        internal static string Correlation(string value)
        {
            Guid id;
            return Guid.TryParseExact(value, "N", out id) ? id.ToString("N") : null;
        }
        internal static void Event(string stage, string id = null, string operation = null, long role = 0, string detail = null)
        {
            if (!Enabled || Volatile.Read(ref closed) != 0) return;
            if (Interlocked.Increment(ref queued) > QueueLimit)
            { Interlocked.Decrement(ref queued); Interlocked.Increment(ref dropped); return; }
            entries.Enqueue(new { stage, id, operation, role, detail, pid,
                thread = Thread.CurrentThread.ManagedThreadId, qpc = Stopwatch.GetTimestamp(), utc = DateTime.UtcNow.ToString("O") });
        }
        static void WriteLoop()
        {
            try
            {
                using (var process = Process.GetCurrentProcess())
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
                using (var output = new StreamWriter(file))
                {
                    output.WriteLine(Protocol.Json().Serialize(new { stage = "runtime-start", pid, qpc = Stopwatch.GetTimestamp(),
                        utc = DateTime.UtcNow.ToString("O"), qpcFrequency = Stopwatch.Frequency, serverGC = System.Runtime.GCSettings.IsServerGC,
                        queueLimit = QueueLimit, fileLimit = FileLimit }));
                    long previous = Stopwatch.GetTimestamp(), nextSample = previous;
                    bool stopping;
                    do
                    {
                        stopping = stop.WaitOne(100);
                        long now = Stopwatch.GetTimestamp();
                        double gap = (now - previous) * 1000.0 / Stopwatch.Frequency;
                        if (gap >= 250 || now >= nextSample || stopping)
                        {
                            int workers, io; ThreadPool.GetAvailableThreads(out workers, out io);
                            output.WriteLine(Protocol.Json().Serialize(new { stage = "runtime-sample", pid, qpc = now,
                                utc = DateTime.UtcNow.ToString("O"), gapMilliseconds = gap,
                                gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2),
                                cpuMilliseconds = process.TotalProcessorTime.TotalMilliseconds, workers, io, dropped = Volatile.Read(ref dropped) }));
                            nextSample = now + Stopwatch.Frequency;
                        }
                        previous = now;
                        object entry;
                        for (int n = 0; n < QueueLimit && entries.TryDequeue(out entry); n++)
                        { Interlocked.Decrement(ref queued); output.WriteLine(Protocol.Json().Serialize(entry)); }
                        output.Flush();
                        if (file.Position >= FileLimit)
                        { output.WriteLine(Protocol.Json().Serialize(new { stage = "runtime-limit", pid })); output.Flush(); return; }
                    } while (!stopping);
                }
            }
            catch (Exception) { /* Evidence I/O must not fail gameplay or transport. */ }
            finally { Volatile.Write(ref closed, 1); }
        }
    }
}
