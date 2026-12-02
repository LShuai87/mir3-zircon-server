// Temporary diagnostics only. Read managed stacks from a PSS clone, never a live CLR.
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;
internal static class CloneTool {
 [DllImport("kernel32.dll",SetLastError=true)] static extern bool IsWow64Process(IntPtr process,out bool wow64);
 static bool Target64(Process process){if(!IsWow64Process(process.Handle,out bool wow64))throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());return Environment.Is64BitOperatingSystem&&!wow64;}
 record Live(long Sequence,long ChangedQpc,int Pid,int ThreadId,bool InsideTimingProbe,string Label);
 static long Now()=>Stopwatch.GetTimestamp();
 static double Ms(long a,long b)=>(b-a)*1000.0/Stopwatch.Frequency;
 static void Line(StreamWriter w,object o){w.WriteLine(JsonSerializer.Serialize(o));w.Flush();}
 static void Root(string root){if(!Path.GetDirectoryName(root)!.Equals(Path.TrimEndingDirectorySeparator(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(root).StartsWith("ZirconBotGameplayTests-",StringComparison.Ordinal)||!File.Exists(Path.Combine(root,".fixture"))) throw new ArgumentException("Marked temporary fixture required");}
 static Process Target(string root,int pid,string role){var p=Process.GetProcessById(pid);string expected=Path.Combine(root,role=="Server"?"bin":"service",role+".exe");if(!string.Equals(p.MainModule!.FileName,expected,StringComparison.OrdinalIgnoreCase)){p.Dispose();throw new ArgumentException("Target executable mismatch");}return p;}
 static Live? Read(MemoryMappedViewAccessor v){long seq=v.ReadInt64(0);if(seq==0||(seq&1)!=0)return null;Thread.MemoryBarrier();long q=v.ReadInt64(8);int pid=v.ReadInt32(16),tid=v.ReadInt32(20),probe=v.ReadInt32(24),n=v.ReadInt32(28);if(n<0||n>192)return null;byte[] text=new byte[n];v.ReadArray(32,text,0,n);Thread.MemoryBarrier();return seq==v.ReadInt64(0)?new(seq,q,pid,tid,probe!=0,Encoding.UTF8.GetString(text)):null;}
 static int Capture(string root,int pid,string role,string output){
  Root(root);if(role!="Server"&&role!="BotService")throw new ArgumentException("Unknown role");if(Path.GetDirectoryName(output)!=root||!Path.GetFileName(output).StartsWith("clone-"))throw new ArgumentException("Output outside fixture");
  using var w=new StreamWriter(output,false,new UTF8Encoding(false));
  try {
   using var p=Target(root,pid,role);bool target64=Target64(p);Line(w,new{stage="clone-begin",qpc=Now(),pid,role,targetArchitecture=target64?"x64":"x86",workerArchitecture=Environment.Is64BitProcess?"x64":"x86",startTimeUtc=p.StartTime.ToUniversalTime().ToString("O")});if(target64!=Environment.Is64BitProcess)throw new InvalidOperationException("Capture worker architecture mismatch");long begin=Now();
   using var target=DataTarget.CreateSnapshotAndAttach(pid);
   Line(w,new{stage="clone-created",qpc=Now(),creationMilliseconds=Ms(begin,Now()),role,pid});
   string dac=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"Microsoft.NET",Environment.Is64BitProcess?"Framework64":"Framework","v4.0.30319","mscordacwks.dll");
   foreach(var info in target.ClrVersions){using var runtime=info.CreateRuntime(dac);foreach(var t in runtime.Threads){
    var frames=new List<object>();string? error=null;try{foreach(var f in t.EnumerateStackTrace(false).Take(96))frames.Add(new{f.InstructionPointer,f.StackPointer,kind=f.Kind.ToString(),method=f.Method?.Signature,display=f.ToString()});}catch(Exception ex){error=ex.ToString();}
    Line(w,new{stage="clone-thread",qpc=Now(),pid,role,version=info.Version.ToString(),osThreadId=t.OSThreadId,managedThreadId=t.ManagedThreadId,state=t.State.ToString(),gcMode=t.GCMode.ToString(),t.IsGc,t.IsFinalizer,t.IsAlive,frames,error});
   }}
   Line(w,new{stage="clone-complete",qpc=Now(),pid,role,elapsedMilliseconds=Ms(begin,Now())});return 0;
  }catch(Exception ex){Line(w,new{stage="clone-error",qpc=Now(),pid,role,error=ex.ToString()});return 2;}
 }
 static void Pair(string root,Live live,int servicePid,int count,string reason,StreamWriter w){
  foreach(string role in new[]{"Server","BotService"}){
   if(role=="BotService"&&live.Label=="wait-critical-calibration")continue;
   int pid=role=="Server"?live.Pid:servicePid;if(pid<=0)continue;
   string output=Path.Combine(root,$"clone-{count:00}-{role}.jsonl");long begin=Now();
   using var target=Target(root,pid,role);bool target64=Target64(target);
    var start=target64?new ProcessStartInfo(Environment.ProcessPath!):new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"dotnet","dotnet.exe"));
    start.UseShellExecute=false;start.CreateNoWindow=true;if(!target64)start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory,"x86","SnapshotTool.dll"));
    foreach(string argument in new[]{"capture",root,pid.ToString(),role,output})start.ArgumentList.Add(argument);
    using var worker=Process.Start(start)!;
   bool finished=worker.WaitForExit(4000);if(!finished){worker.Kill(true);worker.WaitForExit();}
   Line(w,new{stage="clone-result",qpc=Now(),beginQpc=begin,pid,role,capture=count,reason,trigger=live,ok=finished&&worker.ExitCode==0,timedOut=!finished,elapsedMilliseconds=Ms(begin,Now()),output=Path.GetFileName(output)});
  }
 }
 static int Observe(string root,string output){
  Root(root);using var file=new FileStream(Path.Combine(root,"live-state.bin"),FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite);using var map=MemoryMappedFile.CreateFromFile(file,null,512,MemoryMappedFileAccess.ReadWrite,HandleInheritability.None,false);using var v=map.CreateViewAccessor();using var w=new StreamWriter(output,false,new UTF8Encoding(false));
  Line(w,new{stage="ready",qpc=Now(),pid=Environment.ProcessId,qpcFrequency=Stopwatch.Frequency,noDump=true,method="CreateSnapshotAndAttach",staleThresholdMilliseconds=1500,criticalThresholdMilliseconds=1000,maximumGeneralPairs=1,maximumCriticalPairs=1,workerWaitMilliseconds=4000});
  long begin=Now(),prev=begin;var used=new HashSet<long>();int count=0,general=0,critical=0;Process? p=null;
  try{while(Ms(begin,Now())<180000){long q=Now();var live=Read(v);if(p==null&&File.Exists(Path.Combine(root,"target.json"))){using var config=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"target.json")));p=Target(root,config.RootElement.GetProperty("pid").GetInt32(),"Server");Line(w,new{stage="target-validated",qpc=Now(),pid=p.Id,path=p.MainModule!.FileName});}
   long progress=v.ReadInt64(256);int step=v.ReadInt32(264),service=v.ReadInt32(288);double age=progress==0?0:Ms(progress,q);
   Line(w,new{stage="sample",beginQpc=q,endQpc=Now(),gapMilliseconds=Ms(prev,q),live,progressQpc=progress,progressAgeMilliseconds=age,step,servicePid=service});prev=q;
   if(p!=null&&p.HasExited){Line(w,new{stage="target-exited",qpc=Now(),pid=p.Id});return 0;}if(live?.Label=="complete")return 0;
   if(live!=null&&p!=null){if(live.Pid!=p.Id)throw new ArgumentException("Live PID mismatch");bool calibration=live.Label.StartsWith("wait-critical-calibration"),reserved=!calibration&&live.Label.StartsWith("wait-critical-");bool eligible=calibration?count<2:reserved?critical<1:general<1;bool trigger=calibration?Ms(live.ChangedQpc,q)>=1000:reserved?Ms(live.ChangedQpc,q)>=1000:live.Label.StartsWith("wait-")&&progress>=live.ChangedQpc&&age>=1500;
    if(eligible&&trigger&&used.Add(live.Sequence)){if(!calibration){if(reserved)critical++;else general++;}count++;Line(w,new{stage="clone-pair-begin",qpc=Now(),capture=count,trigger=live,progressQpc=progress,progressAgeMilliseconds=age,step});Pair(root,live,service,count,calibration?"calibration":reserved?"critical":"stalled-progress",w);Line(w,new{stage="clone-pair-end",qpc=Now(),capture=count,postLive=Read(v),postProgressQpc=v.ReadInt64(256)});}
   }Thread.Sleep(50);
  }Line(w,new{stage="observer-timeout",qpc=Now()});return 3;}finally{p?.Dispose();}
 }
 static int Main(string[] a){try{if(a.Length==5&&a[0]=="capture")return Capture(Path.GetFullPath(a[1]),int.Parse(a[2]),a[3],Path.GetFullPath(a[4]));if(a.Length==3&&a[0]=="observe")return Observe(Path.GetFullPath(a[1]),Path.GetFullPath(a[2]));return 1;}catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
}
