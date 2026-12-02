// Compiled into the temporary fixture only. Main-thread progress, no gameplay decisions.
internal static class PairedProgress
{
    static System.IO.MemoryMappedFiles.MemoryMappedFile map;
    static System.IO.MemoryMappedFiles.MemoryMappedViewAccessor view;
    internal static long Calls,TotalQpc,MaxQpc;
    internal static void Initialize(string root) {
        var file=new System.IO.FileStream(System.IO.Path.Combine(root,"live-state.bin"),System.IO.FileMode.Open,System.IO.FileAccess.ReadWrite,System.IO.FileShare.ReadWrite);
        map=System.IO.MemoryMappedFiles.MemoryMappedFile.CreateFromFile(file,null,512,System.IO.MemoryMappedFiles.MemoryMappedFileAccess.ReadWrite,System.IO.HandleInheritability.None,false);
        view=map.CreateViewAccessor();Touch(0);
    }
    internal static void Touch(int step) {
        long begin=System.Diagnostics.Stopwatch.GetTimestamp();
        view.Write(264,step);System.Threading.Thread.MemoryBarrier();view.Write(256,begin);
        long elapsed=System.Diagnostics.Stopwatch.GetTimestamp()-begin;Calls++;TotalQpc+=elapsed;MaxQpc=System.Math.Max(MaxQpc,elapsed);
    }
    internal static void Service(int pid) {view.Write(288,pid);}
}
