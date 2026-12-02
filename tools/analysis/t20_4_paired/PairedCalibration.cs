using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
internal static class PairedCalibration {
 static readonly object gate=new object();static readonly ManualResetEvent ready=new ManualResetEvent(false);
 [MethodImpl(MethodImplOptions.NoInlining)] static void HoldPairedCalibrationLock(){lock(gate){ready.Set();Thread.Sleep(6500);}}
 [MethodImpl(MethodImplOptions.NoInlining)] static void WaitForPairedCalibrationLock(){lock(gate){}}
 public static int Main(string[] args){
  if(args.Length==1 && args[0]=="child") {var owner=new Thread(HoldPairedCalibrationLock);owner.Start();ready.WaitOne();WaitForPairedCalibrationLock();owner.Join();return 0;}
  if(args.Length!=2 || File.ReadAllText(Path.Combine(args[0],".fixture"))!=args[1]) return 1;
  LiveInitialization.Initialize(args[0]);PairedProgress.Initialize(args[0]);
  using(var child=Process.Start(new ProcessStartInfo(Path.Combine(args[0],"service","BotService.exe"),"child"){UseShellExecute=false,CreateNoWindow=true})) {
   PairedProgress.Service(child.Id);
   var owner=new Thread(HoldPairedCalibrationLock);owner.Start();ready.WaitOne();
   LiveInitialization.Publish("wait-critical-calibration-lock",false);PairedProgress.Touch(1);WaitForPairedCalibrationLock();owner.Join();child.WaitForExit();
   LiveInitialization.Publish("wait-critical-calibration",false);PairedProgress.Touch(2);Thread.Sleep(2500);
  }
  LiveInitialization.Complete();return 0;
 }
}
