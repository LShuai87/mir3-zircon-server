// Fixture-only live publication. The original timing probe is separately bracketed.
internal static class LiveInitialization
{
    static System.IO.MemoryMappedFiles.MemoryMappedFile map;
    static System.IO.MemoryMappedFiles.MemoryMappedViewAccessor view;
    static readonly System.Collections.Generic.List<object> events = new System.Collections.Generic.List<object>();
    static string root;
    static long sequence;
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint GetCurrentProcessId();
    internal static void Initialize(string directory)
    {
        root = directory;
        var file=new System.IO.FileStream(System.IO.Path.Combine(root,"live-state.bin"),System.IO.FileMode.Open,System.IO.FileAccess.ReadWrite,System.IO.FileShare.ReadWrite);
        map = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateFromFile(file,null,512,System.IO.MemoryMappedFiles.MemoryMappedFileAccess.ReadWrite,System.IO.HandleInheritability.None,false);
        view = map.CreateViewAccessor();
        Publish("live-ready",false);
    }
    internal static void Publish(string label, bool insideTimingProbe)
    {
        if(view==null) return;
        long begin=System.Diagnostics.Stopwatch.GetTimestamp();
        byte[] name=System.Text.Encoding.UTF8.GetBytes(label);
        if(name.Length>192 || events.Count>=480) throw new System.InvalidOperationException("Live probe bound exceeded");
        uint tid=GetCurrentThreadId();
        view.Write(0,++sequence);
        System.Threading.Thread.MemoryBarrier();
        view.Write(8,begin);
        view.Write(16,(int)GetCurrentProcessId());
        view.Write(20,(int)tid);
        view.Write(24,insideTimingProbe?1:0);
        view.Write(28,name.Length);
        view.WriteArray(32,name,0,name.Length);
        System.Threading.Thread.MemoryBarrier();
        view.Write(0,++sequence);
        long end=System.Diagnostics.Stopwatch.GetTimestamp();
        events.Add(new {label,insideTimingProbe,beginQpc=begin,endQpc=end,nativeThreadId=tid,sequence});
    }
    internal static void Complete()
    {
        Publish("complete",false);
        System.IO.File.WriteAllText(System.IO.Path.Combine(root,"live-events.json"),new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new {qpcFrequency=System.Diagnostics.Stopwatch.Frequency,events=events.ToArray()}));
        view.Dispose();map.Dispose();view=null;
    }
}
