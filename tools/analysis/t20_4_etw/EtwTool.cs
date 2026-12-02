using System.Diagnostics;
using System.Text.Json;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

// QPC is intentionally preserved to join the fixture and CLR/kernel events.
#pragma warning disable CS0618
internal static class EtwTool
{
    static void Save(string path, object value) => File.WriteAllText(path, JsonSerializer.Serialize(value));
    static int Capture(string root)
    {
        root = Path.GetFullPath(root);
        // The controller creates this dedicated, single-use directory before elevation.
        string marker = Path.Combine(root, ".t204-etw");
        if (!File.Exists(marker) || File.Exists(Path.Combine(root, "capture.json")) || File.Exists(Path.Combine(root, "trace.etl")))
            throw new ArgumentException("Fresh marked ETW directory required");
        string name = "ZirconT204-" + Guid.NewGuid().ToString("N");
        long begin = Stopwatch.GetTimestamp();
        bool timedOut = false;
        string? error = null;
        try
        {
            using (var session = new TraceEventSession(name, Path.Combine(root, "trace.etl")))
            {
                session.BufferSizeMB = 64;
                session.CircularBufferMB = 256;
                session.EnableKernelProvider(KernelTraceEventParser.Keywords.ContextSwitch |
                    KernelTraceEventParser.Keywords.Dispatcher | KernelTraceEventParser.Keywords.Process |
                    KernelTraceEventParser.Keywords.Thread | KernelTraceEventParser.Keywords.DiskIO |
                    KernelTraceEventParser.Keywords.DiskFileIO | KernelTraceEventParser.Keywords.MemoryHardFaults);
                session.EnableProvider(ClrTraceEventParser.ProviderGuid, TraceEventLevel.Verbose,
                    (ulong)(ClrTraceEventParser.Keywords.GC | ClrTraceEventParser.Keywords.Threading |
                    ClrTraceEventParser.Keywords.Contention | ClrTraceEventParser.Keywords.Exception));
                Save(Path.Combine(root, "ready.json"), new {session = name, beginQpc = begin,
                    readyQpc = Stopwatch.GetTimestamp(), qpcFrequency = Stopwatch.Frequency,
                    circularMegabytes = 256, maximumSeconds = 240, collectorPid = Environment.ProcessId});
                var clock = Stopwatch.StartNew();
                while (!File.Exists(Path.Combine(root, "stop")) && clock.Elapsed.TotalSeconds < 240)
                    Thread.Sleep(50);
                timedOut = clock.Elapsed.TotalSeconds >= 240;
            }
        }
        catch (Exception e) { error = e.ToString(); }
        Save(Path.Combine(root, "capture.json"), new {session = name, beginQpc = begin,
            endQpc = Stopwatch.GetTimestamp(), qpcFrequency = Stopwatch.Frequency, timedOut, error});
        return error != null || timedOut ? 1 : 0;
    }
    static int Sequence(string root)
    {
        root = Path.GetFullPath(root);
        if (!File.Exists(Path.Combine(root, ".t204-etw"))) throw new ArgumentException("Marked controller directory required");
        int result = Capture(Path.Combine(root, "calibration"));
        if (result != 0) return result;
        string countPath = Path.Combine(root, "repetitions.json");
        int repetitions = File.Exists(countPath) ? JsonSerializer.Deserialize<int>(File.ReadAllText(countPath)) : 1;
        if (repetitions < 1 || repetitions > 3) throw new ArgumentException("One to three predeclared captures required");
        for (int i = 1; i <= repetitions; i++)
        {
            string slot = repetitions == 1 ? "game" : "game-" + i.ToString("00");
            string authorized = repetitions == 1 ? "game-authorized" : slot + "-authorized";
            var clock = Stopwatch.StartNew();
            while (!File.Exists(Path.Combine(root, authorized)) && clock.Elapsed.TotalSeconds < 120)
            {
                if (File.Exists(Path.Combine(root, "cancel"))) return 3;
                Thread.Sleep(50);
            }
            if (!File.Exists(Path.Combine(root, authorized))) return 4;
            result = Capture(Path.Combine(root, slot));
            if (result != 0) return result;
        }
        return 0;
    }

    static int Decode(string root, string targetsPath)
    {
        var targets = JsonSerializer.Deserialize<int[]>(File.ReadAllText(targetsPath))!.ToHashSet();
        var threads = new HashSet<int>();
        string path = Path.Combine(root, "events.jsonl");
        if (File.Exists(path)) throw new IOException("Decoded evidence already exists");
        using var writer = new StreamWriter(new FileStream(path, FileMode.CreateNew), new System.Text.UTF8Encoding(false));
        using var source = new ETWTraceEventSource(Path.Combine(root, "trace.etl"));
        long count = 0, firstQpc = long.MaxValue, lastQpc = 0;
        void Emit(TraceEvent e)
        {
            var payload = new Dictionary<string, string>();
            foreach (string key in e.PayloadNames) payload[key] = e.PayloadByName(key)?.ToString() ?? "";
            writer.WriteLine(JsonSerializer.Serialize(new {qpc = e.TimeStampQPC, pid = e.ProcessID,
                tid = e.ThreadID, cpu = e.ProcessorNumber, provider = e.ProviderName,
                name = e.EventName, payload}));
            count++; firstQpc = Math.Min(firstQpc, e.TimeStampQPC); lastQpc = Math.Max(lastQpc, e.TimeStampQPC);
        }
        source.Kernel.ThreadStart += e => { if (targets.Contains(e.ProcessID)) threads.Add(e.ThreadID); };
        source.Kernel.ThreadDCStart += e => { if (targets.Contains(e.ProcessID)) threads.Add(e.ThreadID); };
        source.Kernel.All += e =>
        {
            bool relevant = targets.Contains(e.ProcessID) || threads.Contains(e.ThreadID);
            foreach (string key in e.PayloadNames)
                if ((key.EndsWith("ThreadID") && int.TryParse(e.PayloadByName(key)?.ToString(), out int tid) && threads.Contains(tid)) ||
                    (key.EndsWith("ProcessID") && int.TryParse(e.PayloadByName(key)?.ToString(), out int pid) && targets.Contains(pid)))
                    relevant = true;
            if (relevant) Emit(e);
        };
        source.Clr.All += e => { if (targets.Contains(e.ProcessID)) Emit(e); };
        source.Process();
        Save(Path.Combine(root, "decode.json"), new {targets, threads, count, firstQpc, lastQpc,
            eventsLost = source.EventsLost, qpcFrequency = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "ready.json"))).RootElement.GetProperty("qpcFrequency").GetInt64(),
            completeTrace = source.EventsLost == 0,
            limitation = "Circular overwrite or missing target boundaries must also be checked; EventsLost=0 alone is insufficient."});
        return source.EventsLost == 0 ? 0 : 2;
    }
    static int Main(string[] args)
    {
        try
        {
            if (args.Length == 2 && args[0] == "capture") return Capture(args[1]);
            if (args.Length == 2 && args[0] == "sequence") return Sequence(args[1]);
            if (args.Length == 3 && args[0] == "decode") return Decode(args[1], args[2]);
            Console.Error.WriteLine("capture <fresh-marked-directory> | decode <directory> <target-pids.json>");
            return 64;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
