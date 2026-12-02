using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Diagnostics.Runtime;

internal static class SnapshotTool
{
    [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("dbghelp.dll",SetLastError=true)] static extern bool MiniDumpWriteDump(IntPtr process,int pid,IntPtr file,uint type,IntPtr exception,IntPtr userStream,IntPtr callback);
    static readonly JsonSerializerOptions JsonOptions=new() {WriteIndented=false};
    static long Now()=>Stopwatch.GetTimestamp();
    static void Line(StreamWriter writer,object value) {writer.WriteLine(JsonSerializer.Serialize(value,JsonOptions));writer.Flush();}
    static double Ms(long begin,long end)=>(end-begin)*1000.0/Stopwatch.Frequency;
    sealed record Live(long Sequence,long ChangedQpc,int Pid,int ThreadId,bool InsideTimingProbe,string Label);
    static Live? ReadLive(MemoryMappedViewAccessor view)
    {
        long first=view.ReadInt64(0);
        if(first==0 || (first&1)!=0) return null;
        Thread.MemoryBarrier();
        long changed=view.ReadInt64(8);int pid=view.ReadInt32(16),tid=view.ReadInt32(20),probe=view.ReadInt32(24),length=view.ReadInt32(28);
        if(length<0 || length>192) return null;
        byte[] bytes=new byte[length];view.ReadArray(32,bytes,0,length);
        Thread.MemoryBarrier();
        return first==view.ReadInt64(0)?new(first,changed,pid,tid,probe!=0,Encoding.UTF8.GetString(bytes)):null;
    }
    static void ValidateRoot(string root)
    {
        string parent=Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(root)!);
        if(!parent.Equals(Path.TrimEndingDirectorySeparator(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(root).StartsWith("ZirconBotGameplayTests-",StringComparison.Ordinal) || !File.Exists(Path.Combine(root,".fixture"))) throw new ArgumentException("Marked temporary fixture required");
    }
    static bool WriteDump(Process process,string path,StreamWriter writer,string role,int capture)
    {
        long begin=Now();
        Line(writer,new {stage="process-capture-begin",qpc=begin,capture,role,pid=process.Id,dump=Path.GetFileName(path)});
        IntPtr handle=OpenProcess(0x450,false,process.Id);bool ok=false;int error=0;
        try {
            if(handle!=IntPtr.Zero) {
                using var file=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
                ok=MiniDumpWriteDump(handle,process.Id,file.SafeFileHandle.DangerousGetHandle(),0x1826,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
                error=Marshal.GetLastWin32Error();
            } else error=Marshal.GetLastWin32Error();
        } finally {if(handle!=IntPtr.Zero) CloseHandle(handle);}
        Line(writer,new {stage="process-capture-end",qpc=Now(),capture,role,pid=process.Id,ok,win32Error=ok?0:error,elapsedMilliseconds=Ms(begin,Now())});
        return ok;
    }
    static bool Capture(Process process,string path,StreamWriter writer,string role,int capture)
    {
        long begin=Now();
        using var worker=Process.Start(new ProcessStartInfo(Environment.ProcessPath!) {
            UseShellExecute=false,CreateNoWindow=true,
            ArgumentList={"capture-one",Path.GetDirectoryName(path)!,process.Id.ToString(),role,path}
        })!;
        bool finished=worker.WaitForExit(15000);
        if(!finished) {worker.Kill();worker.WaitForExit();}
        bool ok=finished && worker.ExitCode==0;
        Line(writer,new {stage="bounded-capture-result",qpc=Now(),capture,role,pid=process.Id,ok,timedOut=!finished,elapsedMilliseconds=Ms(begin,Now()),workerPid=worker.Id});
        return ok;
    }
    static Process Validated(int pid,string expected)
    {
        var process=Process.GetProcessById(pid);
        if(!string.Equals(process.MainModule!.FileName,Path.GetFullPath(expected),StringComparison.OrdinalIgnoreCase)) {process.Dispose();throw new InvalidOperationException("Target executable does not belong to fixture");}
        return process;
    }
    static int Observe(string root,string output)
    {
        root=Path.GetFullPath(root);ValidateRoot(root);
        using var fileStream=new FileStream(Path.Combine(root,"live-state.bin"),FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite);
        using var map=MemoryMappedFile.CreateFromFile(fileStream,null,512,MemoryMappedFileAccess.ReadWrite,HandleInheritability.None,false);
        using var view=map.CreateViewAccessor();
        ReadLive(view);JsonSerializer.Serialize(new Live(0,0,0,0,false,"warmup"));
        using var writer=new StreamWriter(output,false,new UTF8Encoding(false));
        Line(writer,new {stage="ready",pid=Environment.ProcessId,qpc=Now(),qpcFrequency=Stopwatch.Frequency,pollMilliseconds=50,maximumDurationSeconds=180,criticalWaitMilliseconds=1000,stalledProgressMilliseconds=1500,startupWaitMilliseconds=4000,otherWaitMilliseconds=16000,maximumGeneralPairs=0,maximumReservedCriticalPairs=0,ordering="Server then BotService; sequential, not simultaneous"});
        long start=Now(),previous=start,validatedQpc=0;int captures=0,general=0,critical=0;Process? target=null;
        var captured=new HashSet<long>();long nextThreads=0;
        try {
            while(Ms(start,Now())<180000) {
                long begin=Now();Live? live=ReadLive(view);
                if(target==null && File.Exists(Path.Combine(root,"target.json"))) {
                    using var config=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"target.json")));
                    int pid=config.RootElement.GetProperty("pid").GetInt32();
                    target=Validated(pid,Path.Combine(root,"bin","Server.exe"));validatedQpc=Now();
                    Line(writer,new {stage="target-validated",qpc=Now(),pid,startTimeUtc=target.StartTime.ToUniversalTime().ToString("O"),path=target.MainModule!.FileName});
                }
                if(live!=null && target!=null && live.Pid!=target.Id) throw new InvalidOperationException("Live PID mismatch");
                if(live==null && target!=null) live=new Live(-1,validatedQpc,target.Id,0,false,"before-first-live");
                long progress=view.ReadInt64(256);int step=view.ReadInt32(264),servicePid=view.ReadInt32(288);
                long readEnd=Now();double progressAge=progress==0?0:Ms(progress,readEnd);
                if(target!=null && live!=null && progressAge>=1000 && Now()>=nextThreads && !target.HasExited) {
                    long osBegin=Now();var threads=new List<object>();
                    try {
                        target.Refresh();
                        foreach(ProcessThread thread in target.Threads) {
                            try {var state=thread.ThreadState;threads.Add(new {tid=thread.Id,state=state.ToString(),wait=state==System.Diagnostics.ThreadState.Wait?thread.WaitReason.ToString():null,cpuMilliseconds=thread.TotalProcessorTime.TotalMilliseconds,main=thread.Id==live.ThreadId});}
                            catch(Exception ex) {threads.Add(new {tid=thread.Id,error=ex.GetType().Name});}
                            finally {thread.Dispose();}
                        }
                    } catch(Exception ex) {Line(writer,new {stage="os-thread-error",beginQpc=osBegin,endQpc=Now(),error=ex.GetType().Name});}
                    Line(writer,new {stage="os-threads",beginQpc=osBegin,endQpc=Now(),live,progressQpc=progress,progressAgeMilliseconds=progressAge,step,threads});nextThreads=Now()+Stopwatch.Frequency/4;
                }

                Line(writer,new {stage="sample",beginQpc=begin,endQpc=readEnd,gapMilliseconds=Ms(previous,begin),live,progressQpc=progress,progressAgeMilliseconds=progressAge,step,servicePid});previous=begin;
                if(target!=null && target.HasExited) {Line(writer,new {stage="target-exited",qpc=Now(),pid=target.Id});return 0;}
                if(live?.Label=="complete") {Line(writer,new {stage="live-complete",qpc=Now()});return 0;}
                if(live!=null && target!=null) {
                    bool reserved=live.Label.StartsWith("wait-critical-",StringComparison.Ordinal);
                    bool wait=live.Label.StartsWith("wait-",StringComparison.Ordinal);
                    double age=Ms(live.ChangedQpc,readEnd);
                    double threshold=reserved?1000:live.Label.StartsWith("wait-startup-",StringComparison.Ordinal)?4000:wait?16000:2000;
                    bool stalled=wait && progress>=live.ChangedQpc && progressAge>=1500;
                    bool eligible=reserved?critical<0:general<0;
                    if(eligible && (age>=threshold || stalled) && captured.Add(live.Sequence)) {
                        if(reserved) critical++;else general++;
                        captures++;long pairBegin=Now();
                        Process? service=null;
                        if(servicePid>0) {
                            try {service=Validated(servicePid,Path.Combine(root,"service","BotService.exe"));}
                            catch(ArgumentException) {Line(writer,new {stage="service-already-exited",qpc=Now(),servicePid});}
                            catch(InvalidOperationException ex) when(ex.Message!="Target executable does not belong to fixture") {Line(writer,new {stage="service-unavailable",qpc=Now(),servicePid,error=ex.Message});}
                        }
                        using(service) {
                            Line(writer,new {stage="capture-begin",qpc=pairBegin,capture=captures,budget=reserved?"reserved-critical":"general",reason=stalled?"main-progress-stalled":"phase-age",trigger=live,ageMilliseconds=age,progressAgeMilliseconds=progressAge,step,servicePid=service?.Id??0,expectedPerturbation=true});
                            bool serverOk=Capture(target,Path.Combine(root,$"slow-{captures:00}-server.dmp"),writer,"Server",captures);
                            // Revalidate identity after Server capture before touching the child.
                            if(service!=null && !service.HasExited) {
                                using var validated=Validated(service.Id,Path.Combine(root,"service","BotService.exe"));
                                Capture(validated,Path.Combine(root,$"slow-{captures:00}-service.dmp"),writer,"BotService",captures);
                            }
                            Line(writer,new {stage="capture-end",qpc=Now(),capture=captures,elapsedMilliseconds=Ms(pairBegin,Now()),postCaptureLive=ReadLive(view),postProgressQpc=view.ReadInt64(256)});
                        }
                    }
                }
                Thread.Sleep(50);
            }
            Line(writer,new {stage="observer-timeout",qpc=Now()});return 3;
        } finally {target?.Dispose();}
    }
    static int Analyze(string dump,string output,string dac)
    {
        using var target=DataTarget.LoadDump(dump);
        var runtimes=new List<object>();
        foreach(var info in target.ClrVersions)
        {
            using var runtime=info.CreateRuntime(dac);
            var threads=new List<object>();
            foreach(var thread in runtime.Threads)
            {
                string? error=null;var frames=new List<object>();
                try {foreach(var frame in thread.EnumerateStackTrace().Take(128)) frames.Add(new {frame.InstructionPointer,frame.StackPointer,kind=frame.Kind.ToString(),method=frame.Method?.Signature,display=frame.ToString()});}
                catch(Exception ex) {error=ex.ToString();}
                threads.Add(new {osThreadId=thread.OSThreadId,managedThreadId=thread.ManagedThreadId,thread.IsAlive,thread.GCMode,frames,error});
            }
            runtimes.Add(new {version=info.Version.ToString(),flavor=info.Flavor.ToString(),threads});
        }
        File.WriteAllText(output,JsonSerializer.Serialize(new {dump=Path.GetFileName(dump),dac,architecture=target.DataReader.Architecture.ToString(),runtimes},new JsonSerializerOptions {WriteIndented=true}));
        return runtimes.Count>0?0:4;
    }
    static int Main(string[] args)
    {
        try
        {
            if(args.Length==5 && args[0]=="capture-one") {
                string root=Path.GetFullPath(args[1]);ValidateRoot(root);
                string role=args[3];if(role!="Server" && role!="BotService") return 1;
                string output=Path.GetFullPath(args[4]);if(Path.GetDirectoryName(output)!=root || !Path.GetFileName(output).StartsWith("slow-")) return 1;
                using var process=Validated(int.Parse(args[2]),Path.Combine(root,role=="Server"?"bin":"service",role+".exe"));
                using var writer=new StreamWriter(output+".capture.jsonl",false,new UTF8Encoding(false));
                return WriteDump(process,output,writer,role,0)?0:2;
            }
            if(args.Length==3 && args[0]=="observe") return Observe(args[1],args[2]);
            if(args.Length==4 && args[0]=="analyze") return Analyze(args[1],args[2],args[3]);
            Console.Error.WriteLine("observe <marked-root> <jsonl> | analyze <dump> <json> <matching-framework-dac>");return 1;
        }
        catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}
    }
}
