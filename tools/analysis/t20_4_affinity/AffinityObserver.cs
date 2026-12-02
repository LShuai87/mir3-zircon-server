using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

// Read-only OS probe. Never suspend threads, capture dumps, or change scheduling.
internal static class AffinityObserver
{
    [StructLayout(LayoutKind.Sequential)] struct GroupAffinity
    {
        public UIntPtr Mask;
        public ushort Group, Reserved0, Reserved1, Reserved2;
    }
    [StructLayout(LayoutKind.Sequential)] struct ProcessorNumber
    {
        public ushort Group;
        public byte Number, Reserved;
    }
    [DllImport("kernel32.dll", SetLastError=true)] static extern IntPtr OpenThread(uint access, bool inherit, int tid);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool GetThreadGroupAffinity(IntPtr thread, out GroupAffinity affinity);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool GetThreadIdealProcessorEx(IntPtr thread, out ProcessorNumber processor);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool GetThreadSelectedCpuSets(IntPtr thread, [Out] uint[]? ids, uint count, out uint required);
    [DllImport("kernel32.dll", SetLastError=true)] static extern int GetThreadPriority(IntPtr thread);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    static long Now() => Stopwatch.GetTimestamp();
    static void Write(StreamWriter writer, object value) { writer.WriteLine(JsonSerializer.Serialize(value)); writer.Flush(); }
    static object ThreadInfo(ProcessThread thread)
    {
        IntPtr handle = OpenThread(0x0040, false, thread.Id); // THREAD_QUERY_INFORMATION
        if (handle == IntPtr.Zero) return new {tid=thread.Id, error=Marshal.GetLastWin32Error()};
        try
        {
            bool groupOk=GetThreadGroupAffinity(handle,out var group);
            int groupError=groupOk?0:Marshal.GetLastWin32Error();
            bool idealOk=GetThreadIdealProcessorEx(handle,out var ideal);
            int idealError=idealOk?0:Marshal.GetLastWin32Error();
            bool setsOk=GetThreadSelectedCpuSets(handle,null,0,out uint needed);
            int setsError=setsOk?0:Marshal.GetLastWin32Error();
            uint[] ids=new uint[needed];
            if(needed>0) { setsOk=GetThreadSelectedCpuSets(handle,ids,needed,out needed); setsError=setsOk?0:Marshal.GetLastWin32Error(); }
            var state=thread.ThreadState;
            return new {tid=thread.Id, state=state.ToString(), wait=state==System.Diagnostics.ThreadState.Wait?thread.WaitReason.ToString():null,
                basePriority=thread.BasePriority, currentPriority=thread.CurrentPriority, relativePriority=GetThreadPriority(handle),
                cpuMilliseconds=thread.TotalProcessorTime.TotalMilliseconds,
                groupOk, groupError, group=group.Group, affinityMask=group.Mask.ToUInt64(), idealOk, idealError,
                idealGroup=ideal.Group, idealProcessor=ideal.Number, selectedCpuSetsOk=setsOk, selectedCpuSetsError=setsError, selectedCpuSets=ids};
        }
        finally { CloseHandle(handle); }
    }
    static void Sample(StreamWriter writer, Process process, string role)
    {
        long begin=Now();
        try
        {
            process.Refresh();
            var threads=new List<object>();
            foreach(ProcessThread thread in process.Threads)
            {
                try { threads.Add(ThreadInfo(thread)); }
                catch(Exception ex) { threads.Add(new {tid=thread.Id,error=ex.GetType().Name}); }
                finally { thread.Dispose(); }
            }
            Write(writer,new {stage="affinity",role,pid=process.Id,beginQpc=begin,endQpc=Now(),
                processAffinityMask=(ulong)process.ProcessorAffinity.ToInt64(),priorityClass=process.PriorityClass.ToString(),threads});
        }
        catch(Exception ex) { Write(writer,new {stage="sample-error",role,pid=process.Id,beginQpc=begin,endQpc=Now(),error=ex.ToString()}); }
    }
    static Process Validated(int pid,string expected)
    {
        var process=Process.GetProcessById(pid);
        if(!string.Equals(process.MainModule!.FileName,Path.GetFullPath(expected),StringComparison.OrdinalIgnoreCase))
        { process.Dispose(); throw new InvalidOperationException("Target executable does not belong to fixture"); }
        return process;
    }
    static int Main(string[] args)
    {
        if(args.Length!=3 || args[0]!="observe") return 64;
        string root=Path.GetFullPath(args[1]);
        if(!root.StartsWith(Path.GetTempPath(),StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(root).StartsWith("ZirconBotGameplayTests-") || !File.Exists(Path.Combine(root,".fixture"))) return 65;
        using var writer=new StreamWriter(new FileStream(args[2],FileMode.CreateNew),new UTF8Encoding(false));
        Write(writer,new {stage="ready",pid=Environment.ProcessId,qpc=Now(),qpcFrequency=Stopwatch.Frequency,pollMilliseconds=100,maximumSeconds=180,readOnly=true});
        long start=Now(),previous=start,nextExternal=0;
        Process? server=null,service=null;
        try
        {
            while((Now()-start)/(double)Stopwatch.Frequency<180)
            {
                long begin=Now();
                if(server==null && File.Exists(Path.Combine(root,"target.json")))
                {
                    using var target=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"target.json")));
                    server=Validated(target.RootElement.GetProperty("pid").GetInt32(),Path.Combine(root,"bin/Server.exe"));
                }
                if(server!=null && server.HasExited) { Write(writer,new {stage="target-exited",pid=server.Id,qpc=Now()}); return 0; }
                if(service==null && File.Exists(Path.Combine(root,"service.pid")))
                    service=Validated(int.Parse(File.ReadAllText(Path.Combine(root,"service.pid"))),Path.Combine(root,"service/BotService.exe"));
                if(server!=null) Sample(writer,server,"Server");
                if(service!=null && !service.HasExited) Sample(writer,service,"BotService");
                if(begin>=nextExternal)
                {
                    var external=new List<object>();
                    foreach(var process in Process.GetProcessesByName("Zed"))
                        using(process) { try { external.Add(new {pid=process.Id,priorityClass=process.PriorityClass.ToString(),affinityMask=(ulong)process.ProcessorAffinity.ToInt64()}); } catch(Exception ex) {external.Add(new {pid=process.Id,error=ex.GetType().Name});} }
                    Write(writer,new {stage="external-observation",beginQpc=begin,endQpc=Now(),processName="Zed",processes=external});
                    nextExternal=begin+Stopwatch.Frequency;
                }
                Write(writer,new {stage="sample",beginQpc=begin,endQpc=Now(),gapMilliseconds=(begin-previous)*1000.0/Stopwatch.Frequency,servicePid=service?.Id??0});
                previous=begin; Thread.Sleep(100);
            }
            Write(writer,new {stage="watchdog",qpc=Now()}); return 2;
        }
        catch(Exception ex) { Write(writer,new {stage="observer-error",qpc=Now(),error=ex.ToString()}); return 1; }
        finally { server?.Dispose(); service?.Dispose(); }
    }
}
