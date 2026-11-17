using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime;

// Standalone .NET Framework probe: no game assemblies, listeners, or databases.
internal static class GcRuntimeProbe
{
    static object live;
    public static int Main()
    {
        Console.WriteLine("ServerGC=" + GCSettings.IsServerGC + " CPUs=" + Environment.ProcessorCount + " CLR=" + Environment.Version);
        for (int generation = 0; generation <= 2; generation++)
        {
            live = new byte[100000 + generation];
            var watch = Stopwatch.StartNew();
            GC.Collect(generation, GCCollectionMode.Forced, true);
            watch.Stop();
            Console.WriteLine("GC gen=" + generation + " elapsedMs=" + watch.Elapsed.TotalMilliseconds.ToString("R", CultureInfo.InvariantCulture));
        }
        GC.KeepAlive(live);
        return 0;
    }
}
