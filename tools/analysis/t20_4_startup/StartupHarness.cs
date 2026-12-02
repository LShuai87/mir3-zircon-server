using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using BotContracts;
using Server.Bots;
using Server.Envir;

internal static class T204Entry
{
    public static int Main(string[] args) { return GameplayTests.T204Run(args); }
}
internal static partial class GameplayTests
{
    static readonly List<object> startupPhases = new List<object>();
    static void StartupWait(Action pump, Func<bool> done, string phase, Service service)
    {
        long begin = Stopwatch.GetTimestamp();
        bool passed = false;
        try { Until(pump, done, phase, service); passed = true; }
        finally
        {
            long end = Stopwatch.GetTimestamp();
            var value = new {phase, beginQpc=begin, endQpc=end,
                elapsedMilliseconds=(end-begin)*1000.0/Stopwatch.Frequency, passed};
            startupPhases.Add(value);
            Console.WriteLine("STARTUP PHASE: " + Protocol.Json().Serialize(value));
        }
    }
    internal static int T204Run(string[] args)
    {
        bool passed=false, fixtureValidated=false;
        try
        {
            if(args.Length!=4 || (args[3]!="proxy" && args[3]!="direct")) throw new ArgumentException("root marker service proxy|direct required");
            root=Path.GetFullPath(args[0]); executable=Path.GetFullPath(args[2]);
            string temp=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
            if(!root.StartsWith(temp,StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(root).StartsWith("ZirconBotGameplayTests-",StringComparison.Ordinal) || File.ReadAllText(Path.Combine(root,".fixture"))!=args[1]) throw new ArgumentException("Refusing nonfixture path");
            if(!executable.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Service must belong to this fixture");
            fixtureValidated=true;
            Console.WriteLine("STARTUP RUNTIME: "+Protocol.Json().Serialize(new {pid=Process.GetCurrentProcess().Id, serverGC=System.Runtime.GCSettings.IsServerGC, processors=Environment.ProcessorCount, clr=Environment.Version.ToString(), qpcFrequency=Stopwatch.Frequency, mode=args[3], runtimeTrace=BotDiagnostics.BotRuntimeTrace.Enabled}));
            Setup(); world.Shutdown();
            string endpoint=Endpoint(), proxyEndpoint=Endpoint(), token=new string('q',40), configPath=Path.Combine(root,"b-bots.json");
            Environment.SetEnvironmentVariable("ZIRCON_B_FIXTURE_TOKEN",token);
            string selected=args[3]=="proxy"?proxyEndpoint:endpoint;
            File.WriteAllText(executable+".config","<configuration><appSettings><add key=\"Endpoint\" value=\""+selected+"\"/><add key=\"ServiceId\" value=\"fixture\"/><add key=\"TokenEnvironment\" value=\"ZIRCON_B_FIXTURE_TOKEN\"/></appSettings></configuration>");
            File.WriteAllText(configPath,Protocol.Json().Serialize(configuration));
            var timer=Stopwatch.StartNew(); var origin=SEnvir.Now; session=null; lease=null;
            world=new BotWorld(); coordinator=new BotCoordinator("fixture",()=>timer.ElapsedMilliseconds,world,new BotLimits(),manager); coordinator.Ready();
            using(var gateway=new BotGateway(endpoint,token,"fixture",coordinator,new BotLimits(),timer,message=>SEnvir.Log(message)))
            using(var proxy=args[3]=="proxy"?new FaultProxy(proxyEndpoint,endpoint,false):null)
            {
                gateway.Start();
                Action pump=()=> { SEnvir.Now=origin.AddMilliseconds(timer.ElapsedMilliseconds); foreach(var p in SEnvir.Players.ToArray()) for(int n=p.ActionList.Count-1;n>=0;n--) if(p.ActionList[n].Time<=SEnvir.Now) { var a=p.ActionList[n]; p.ActionList.RemoveAt(n); p.ProcessAction(a); } gateway.Pump(); };
                using(var service=new Service())
                {
                    Console.WriteLine("STARTUP SERVICE PID: "+service.Process.Id);
                    StartupWait(pump,()=>service.Has("Registered:"),"register",service);
                    service.Send("reload "+configPath); StartupWait(pump,()=>service.Has("Configuration active:"),"activate",service);
                    int started=service.Count("Gameplay started:");
                    service.Send("run "+character.Index); StartupWait(pump,()=>P!=null && service.Count("Gameplay started:")>started,"initial-explicit-run",service);
                    service.Send("stop "+character.Index); StartupWait(pump,()=>P==null,"individual-stop",service);
                    started=service.Count("Gameplay started:");
                    service.Send("plan-start farm 1"); StartupWait(pump,()=>P!=null && service.Count("Gameplay started:")>started,"initial-plan-start",service);
                    service.Send("stop "+character.Index); StartupWait(pump,()=>P==null,"suppress-plan-role",service);
                    long holdStart=timer.ElapsedMilliseconds;
                    while(timer.ElapsedMilliseconds-holdStart<2400) {pump(); Thread.Sleep(10);}
                    Assert(P==null,"manual stop suppresses plan during 2400ms observation");
                    started=service.Count("Gameplay started:");
                    service.Send("plan-start farm 1"); StartupWait(pump,()=>P!=null && service.Count("Gameplay started:")>started,"plan-reenable",service);
                    service.Send("plan-stop farm"); StartupWait(pump,()=>P==null,"plan-stop",service);
                    started=service.Count("Gameplay started:");
                    service.Send("plan-start farm 1"); StartupWait(pump,()=>P!=null && service.Count("Gameplay started:")>started,"plan-restart",service);
                    service.Send("stop-all"); StartupWait(pump,()=>P==null,"stop-all",service);
                    started=service.Count("Gameplay started:");
                    service.Send("run "+character.Index); StartupWait(pump,()=>P!=null && service.Count("Gameplay started:")>started,"explicit-run-after-stop-all",service);
                    service.Send("stop-all"); StartupWait(pump,()=>P==null,"final-stop-all",service);
                    Assert(!service.Has("Session lost:") && !service.Has("NotConnected:"),"no connection/session loss in startup window");
                    service.Send("quit"); StartupWait(pump,()=>service.Process.HasExited,"service-quit",service);
                    service.Process.WaitForExit(); Assert(service.Process.ExitCode==0,"service exits zero");
                }
                if(proxy!=null) File.WriteAllText(Path.Combine(root,"proxy-metrics.json"),Protocol.Json().Serialize(new {proxy.Requests,proxy.Bytes,proxy.MaxBytes,latenciesMilliseconds=proxy.Latencies.ToArray(),faultInjection=false}));
            }
            world.Shutdown(); Assert(P==null,"ordinary offline cleanup complete");
            passed=true; Console.WriteLine("PASS: T20.4 startup diagnostic "+checks+" assertions"); return 0;
        }
        catch(Exception ex) {Console.Error.WriteLine(ex); foreach(var line in SEnvir.DisplayLogs) Console.Error.WriteLine(line); return 1;}
        finally
        {
            if(fixtureValidated && Directory.Exists(root)) File.WriteAllText(Path.Combine(root,"startup-phases.json"),Protocol.Json().Serialize(new {passed,qpcFrequency=Stopwatch.Frequency,phases=startupPhases.ToArray()}));
        }
    }
}