using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;

// Offline only. Export CPU occupancy around the explicitly bounded GC pauses.
internal static class SchedulerDecode
{
#pragma warning disable CS0618 // QPC is necessary to correlate the frozen process logs.
    internal sealed class Window
    {
        public long beginQpc { get; set; }
        public long endQpc { get; set; }
    }
    static int Main(string[] args)
    {
        if (args.Length != 3) return 64;
        var windows = JsonSerializer.Deserialize<Window[]>(File.ReadAllText(args[1]))!;
        if (windows.Length == 0 || windows.Any(w => w.endQpc <= w.beginQpc || w.endQpc-w.beginQpc > 600_000_000)) return 65;
        // CreateNew is deliberate: frozen evidence must never be overwritten.
        using var writer = new StreamWriter(new FileStream(args[2],FileMode.CreateNew),new UTF8Encoding(false));
        using var source = new ETWTraceEventSource(args[0]);
        long count=0;
        source.Kernel.All += e =>
        {
            if (e.EventName != "Thread/CSwitch") return;
            if (!windows.Any(w => w.beginQpc-10_000_000 <= e.TimeStampQPC && e.TimeStampQPC <= w.endQpc+10_000_000)) return;
            var payload=new Dictionary<string,string>();
            foreach(string key in e.PayloadNames) payload[key]=e.PayloadByName(key)?.ToString() ?? "";
            writer.WriteLine(JsonSerializer.Serialize(new {qpc=e.TimeStampQPC,cpu=e.ProcessorNumber,payload}));count++;
        };
        source.Process();
        Console.WriteLine(JsonSerializer.Serialize(new {count,eventsLost=source.EventsLost}));
        return source.EventsLost==0 ? 0 : 2;
    }
}
