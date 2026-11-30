using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using Client.Envir;

internal static class MovementTraceTests
{
    private static int _checks;

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        _checks++;
    }

    private static long Milliseconds(int value) => Stopwatch.Frequency * value / 1000;

    private static void Sample(MovementTrace trace, long timestamp, int floorMs, int lightMs, out string report)
    {
        trace.BeginFrame();
        if (floorMs != 0) trace.RecordFloor(Milliseconds(floorMs));
        if (lightMs != 0) trace.RecordLight(Milliseconds(lightMs));
        report = trace.Presented(timestamp);
    }

    public static void Main()
    {
        Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        var trace = new MovementTrace();
        Check(trace.Flush() == null, "Empty windows should not be logged.");

        Sample(trace, 0, 8, 8, out string report);
        Check(report == null, "The first present only primes the clock.");
        Sample(trace, Milliseconds(10), 2, 1, out report);
        Check(report == null, "Do not auto-report a partial window.");
        Sample(trace, Milliseconds(30), 4, 3, out report);
        Sample(trace, Milliseconds(60), 0, 2, out report);
        trace.BeginFrame();
        trace.RecordFloor(Milliseconds(50)); // No subsequent successful present.

        report = trace.Flush();
        Check(report.Contains("seconds=0.060 intervals=3 presentP50Ms=20.000 presentP95Ms=30.000 presentP99Ms=30.000"),
            "Present percentiles and invariant log format: " + report);
        Check(report.Contains("floorRebuilds=2 floorRebuildsPerSecond=33.33 floorMeanCpuMs=3.000"),
            "Count only floor work in sampled frames: " + report);
        Check(report.Contains("lightRebuilds=3 lightMeanCpuMs=2.000"), "Light work is tracked independently: " + report);
        Check(trace.Flush() == null, "A flushed window cannot be reported twice.");

        Sample(trace, Milliseconds(10000), 0, 0, out report);
        Sample(trace, Milliseconds(39999), 0, 0, out report);
        Check(report == null, "Automatically report only from 30 seconds onward.");
        Sample(trace, Milliseconds(40000), 0, 0, out report);
        Check(report.Contains("seconds=30.000 intervals=2"), "Log time between windows must not enter the next sample: " + report);
        Check(report.Contains("floorRebuilds=0 floorRebuildsPerSecond=0.00 floorMeanCpuMs=0.000"),
            "No texture work results in zero counts and averages: " + report);
        Check(trace.Flush() == null, "Auto-report also resets the window.");
        Console.WriteLine("MovementTrace: PASS ({0} checks).", _checks);
    }
}
