using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Linq;
using BotContracts;

internal static class InitializationTiming
{
    static readonly List<object> marks = new List<object>();
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    internal static void Mark(string name)
    {
        long qpc=Stopwatch.GetTimestamp();
        using(var p=Process.GetCurrentProcess())
            marks.Add(new {name,qpc,utc=DateTime.UtcNow.ToString("O"),nativeThreadId=GetCurrentThreadId(),
                managedThreadId=System.Threading.Thread.CurrentThread.ManagedThreadId,
                cpuMilliseconds=p.TotalProcessorTime.TotalMilliseconds,gc0=GC.CollectionCount(0),gc1=GC.CollectionCount(1),gc2=GC.CollectionCount(2)});
        if(marks.Count>160) throw new InvalidOperationException("Initialization mark bound exceeded");
    }
    static int checkpoint;
    internal static bool Checkpoint()
    {
        string label="checkpoint-"+(++checkpoint);
        Mark(label+"-begin");
        try { return Server.Envir.SEnvir.BotCheckpoint(); }
        finally { Mark(label+"-end"); }
    }
    internal static void Save(string root, int exitCode)
    {
        File.WriteAllText(Path.Combine(root,"initialization-timings.json"),Protocol.Json().Serialize(
            new {qpcFrequency=Stopwatch.Frequency,pid=Process.GetCurrentProcess().Id,exitCode,marks=marks.ToArray(),checkpointLogs=Server.Envir.SEnvir.DisplayLogs.Where(line=>line.Contains("Bot checkpoint:")).ToArray()}));
    }
}
internal static class T204InitialEntry
{
    public static int Main(string[] args)
    {
        InitializationTiming.Mark("entry");
        // Reject before creating any output. Same isolated fixture contract as the original harness.
        if(args.Length!=4) return 1;
        string root=Path.GetFullPath(args[0]), temp=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        if(!root.StartsWith(temp,StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(root).StartsWith("ZirconBotGameplayTests-",StringComparison.Ordinal) || !File.Exists(Path.Combine(root,".fixture")) || File.ReadAllText(Path.Combine(root,".fixture"))!=args[1]) return 1;
        int code=1;
        try { code=Run(args); return code; }
        finally { InitializationTiming.Mark("exit"); InitializationTiming.Save(root,code); }
    }
    [MethodImpl(MethodImplOptions.NoInlining)] static int Run(string[] args) { return T204Entry.Main(args); }
}
