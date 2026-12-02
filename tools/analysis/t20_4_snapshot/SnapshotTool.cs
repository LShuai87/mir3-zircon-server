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
    static int Observe(string root,string output)
    {
        root=Path.GetFullPath(root);ValidateRoot(root);
        using var fileStream=new FileStream(Path.Combine(root,"live-state.bin"),FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite);
        using var map=MemoryMappedFile.CreateFromFile(fileStream,null,512,MemoryMappedFileAccess.ReadWrite,HandleInheritability.None,false);
        using var view=map.CreateViewAccessor();
        // Warm local poll/JSON and process lookup before publishing readiness.
        ReadLive(view);JsonSerializer.Serialize(new Live(0,0,0,0,false,"warmup"));using(var self=Process.GetCurrentProcess()) { _=self.StartTime; }
        using var writer=new StreamWriter(output,false,new UTF8Encoding(false));
        Line(writer,new {stage="ready",pid=Environment.ProcessId,qpc=Now(),qpcFrequency=Stopwatch.Frequency,pollMilliseconds=50,initializationTriggerMilliseconds=2000,phaseWaitTriggerMilliseconds=4000,maximumDumps=2,maximumDurationSeconds=180});
        long start=Now(),previous=start;int captures=0;var captured=new HashSet<long>();Process? target=null;
        try
        {
            while(Ms(start,Now())<180000)
            {
                long begin=Now();Live? live=ReadLive(view);
                if(target==null && File.Exists(Path.Combine(root,"target.json")))
                {
                    using var config=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"target.json")));
                    int pid=config.RootElement.GetProperty("pid").GetInt32();
                    target=Process.GetProcessById(pid);
                    string expected=Path.GetFullPath(Path.Combine(root,"bin","Server.exe"));
                    if(!string.Equals(target.MainModule!.FileName,expected,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Target executable does not belong to fixture");
                    Line(writer,new {stage="target-validated",qpc=Now(),pid,startTimeUtc=target.StartTime.ToUniversalTime().ToString("O"),path=target.MainModule.FileName});
                }
                if(live!=null && target!=null && live.Pid!=target.Id) throw new InvalidOperationException("Live PID mismatch");
                long readEnd=Now();
                Line(writer,new {stage="sample",beginQpc=begin,endQpc=readEnd,gapMilliseconds=Ms(previous,begin),live});previous=begin;
                if(target!=null && target.HasExited) {Line(writer,new {stage="target-exited",qpc=Now(),pid=target.Id});return 0;}
                if(live?.Label=="complete") {Line(writer,new {stage="live-complete",qpc=Now()});return 0;}
                bool phase=live?.Label.StartsWith("wait-",StringComparison.Ordinal)==true || live?.Label.StartsWith("register-wait",StringComparison.Ordinal)==true;
                double threshold=phase?4000:2000;
                if(live!=null && target!=null && Ms(live.ChangedQpc,readEnd)>=threshold && captures<2 && captured.Add(live.Sequence))
                {
                    captures++;
                    string dumpPath=Path.Combine(root,$"slow-{captures:00}.dmp");
                    long dumpBegin=Now();
                    Line(writer,new {stage="capture-begin",qpc=dumpBegin,capture=captures,trigger=live,ageMilliseconds=Ms(live.ChangedQpc,readEnd),dump=Path.GetFileName(dumpPath),expectedPerturbation=true});
                    IntPtr handle=OpenProcess(0x450,false,target.Id);bool ok=false;int error;
                    try
                    {
                        if(handle!=IntPtr.Zero)
                        {
                            using var file=new FileStream(dumpPath,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
                            // Full private memory + handles + unloaded modules + full memory/thread info.
                            ok=MiniDumpWriteDump(handle,target.Id,file.SafeFileHandle.DangerousGetHandle(),0x1826,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
                            error=Marshal.GetLastWin32Error();
                        }
                        else error=Marshal.GetLastWin32Error();
                    }
                    finally { if(handle!=IntPtr.Zero) CloseHandle(handle); }
                    Line(writer,new {stage="capture-end",qpc=Now(),capture=captures,ok,win32Error=ok?0:error,elapsedMilliseconds=Ms(dumpBegin,Now()),postCaptureLive=ReadLive(view)});
                    if(!ok) return 2;
                }
                Thread.Sleep(50);
            }
            Line(writer,new {stage="observer-timeout",qpc=Now()});return 3;
        }
        finally {target?.Dispose();}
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
            if(args.Length==3 && args[0]=="observe") return Observe(args[1],args[2]);
            if(args.Length==4 && args[0]=="analyze") return Analyze(args[1],args[2],args[3]);
            Console.Error.WriteLine("observe <marked-root> <jsonl> | analyze <dump> <json> <matching-framework-dac>");return 1;
        }
        catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}
    }
}
