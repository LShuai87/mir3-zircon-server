// .NET Framework artificial GC / Sleep / lock events, compiled separately x64/x86.
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
class EtwCalibration
{
    [DllImport("kernel32.dll")] static extern int GetCurrentThreadId();
    public static int Main(string[] args)
    {
        if(args.Length!=1 || !Directory.Exists(args[0])) return 64;
        int pid=Process.GetCurrentProcess().Id,tid=GetCurrentThreadId();
        long begin=Stopwatch.GetTimestamp();
        var buffer=new byte[16*1024*1024];
        long gcBegin=Stopwatch.GetTimestamp();
        GC.Collect(2,GCCollectionMode.Forced,true);GC.WaitForPendingFinalizers();
        long gcEnd=Stopwatch.GetTimestamp();
        long sleepBegin=Stopwatch.GetTimestamp();Thread.Sleep(350);long sleepEnd=Stopwatch.GetTimestamp();
        object gate=new object();var ready=new ManualResetEvent(false);
        var owner=new Thread(()=>{lock(gate){ready.Set();Thread.Sleep(350);}});
        owner.Start();ready.WaitOne();
        long lockBegin=Stopwatch.GetTimestamp();lock(gate){}long lockEnd=Stopwatch.GetTimestamp();owner.Join();
        GC.KeepAlive(buffer);
        File.WriteAllText(Path.Combine(args[0],"calibration-"+pid+".json"),new JavaScriptSerializer().Serialize(new {
            pid,tid,pointerBytes=IntPtr.Size,clr=Environment.Version.ToString(),serverGC=System.Runtime.GCSettings.IsServerGC,
            qpcFrequency=Stopwatch.Frequency,beginQpc=begin,endQpc=Stopwatch.GetTimestamp(),gcBegin,gcEnd,sleepBegin,sleepEnd,lockBegin,lockEnd}));
        return 0;
    }
}
