using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;

internal static class SnapshotCalibration
{
    static readonly object gate=new object();
    static readonly ManualResetEvent ownerReady=new ManualResetEvent(false);
    [MethodImpl(MethodImplOptions.NoInlining)] static void HoldCalibrationLock()
    {
        lock(gate) { ownerReady.Set(); Thread.Sleep(6000); }
    }
    [MethodImpl(MethodImplOptions.NoInlining)] static void WaitForCalibrationLock()
    {
        lock(gate) { }
    }
    public static int Main(string[] args)
    {
        try { return Run(args); }
        catch(Exception ex) { Console.Error.WriteLine(ex.GetType().FullName); Console.Error.WriteLine(ex.Message); return 1; }
    }
    static int Run(string[] args)
    {
        if(args.Length!=2) return 1;
        string root=Path.GetFullPath(args[0]);
        if(Path.GetDirectoryName(root)!=Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar) || !Path.GetFileName(root).StartsWith("ZirconBotGameplayTests-") || File.ReadAllText(Path.Combine(root,".fixture"))!=args[1]) return 1;
        LiveInitialization.Initialize(root);
        var owner=new Thread(HoldCalibrationLock);owner.Start();ownerReady.WaitOne();
        LiveInitialization.Publish("calibration-lock-wait",false);
        WaitForCalibrationLock();
        LiveInitialization.Publish("calibration-lock-released",false);
        owner.Join();LiveInitialization.Complete();return 0;
    }
}
