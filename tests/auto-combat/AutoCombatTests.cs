using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using Client.Envir;
using Client.Models.Automation;
using Client.Models.Combat;
using Client.Navigation;
using Library;
internal static class AutoCombatTests
{
    private static int checks;
    private static readonly DateTime Now = new DateTime(2026, 11, 13);
    private static void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
    private static void Field(object o, string name, object value) { o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).SetValue(o,value); }
    private static CombatTargetSnapshot Mob(uint id, int x, int y) => new CombatTargetSnapshot { Id=id, Location=new Point(x,y), MapIndex=1, Visible=true };
    private static TargetSearchResult Run(AutoCombatTargetSelector selector, Point user, NavigationGrid grid, int min=1, int max=1, int range=0)
    {
        TargetSearchResult result = TargetSearchResult.Searching;
        for(int i=0;i<200 && result==TargetSearchResult.Searching;i++) result=selector.Step(Now,user,grid,min,max,range);
        return result;
    }
    private static void Selection()
    {
        var settings=AutoCombatSettings.Defaults(MirClass.Warrior); var center=new Point(8,8); var target=Mob(1,8,8);
        Check(AutoCombatTargetSelector.Eligible(target,1,center,settings),"ordinary known monster");
        foreach(var invalid in new Action<CombatTargetSnapshot>[] { x=>x.Dead=true,x=>x.Visible=false,x=>x.Pet=true,x=>x.Companion=true,x=>x.Boss=true,x=>x.AI=-1,x=>x.MapIndex=2,x=>x.Id=0,x=>x.Location=new Point(17,8) })
        { target=Mob(1,8,8);invalid(target);Check(!AutoCombatTargetSelector.Eligible(target,1,center,settings),"invalid target excluded"); }
        target=Mob(1,16,16);Check(AutoCombatTargetSelector.Eligible(target,1,center,settings),"Chebyshev inclusive boundary");
        var selector=new AutoCombatTargetSelector();var grid=new NavigationGrid(20,20,p=>true,new HashSet<Point>{new Point(9,9)},new HashSet<Point>{new Point(10,10)});
        Check(!grid.CanEnter(new Point(0,20)) && !grid.CanEnter(new Point(-1,0)) && !grid.CanEnter(new Point(9,9)) && !grid.CanEnter(new Point(10,10)),"bounds portal occupancy");
        selector.Update(new CombatTargetSnapshot[0],1,center,center,settings);
        Check(Run(selector,center,grid)==TargetSearchResult.NoEligibleKnownTarget,"only zero candidates means no known target");
        var mobs=new[]{Mob(2,10,8),Mob(1,8,10)};selector.Update(mobs,1,center,center,settings);
        Check(Run(selector,center,grid)==TargetSearchResult.TargetFound && selector.Target.Id==1,"stable distance and ID ordering");
        Check(selector.Path.All(p=>NavigationGrid.Distance(center,p)<=settings.Radius),"path stays in bounds");
        selector.Reset();selector.Update(new[]{Mob(1,14,8)},1,center,center,settings);
        Check(Run(selector,center,grid,4,6,10)==TargetSearchResult.TargetFound && selector.Path.Count==1,"ranged legal cast uses current location");
        selector.Reset();selector.Update(new[]{Mob(1,14,8)},1,center,center,settings);
        var blocked=new NavigationGrid(20,20,p=>false,null,null);
        Check(Run(selector,center,blocked)==TargetSearchResult.TemporarilyUnreachable,"unreachable is not empty");
        Check(selector.KnownEligibleCount==1 && selector.UnreachableCount(Now)==1 && selector.ReachableCount==0 && selector.UnevaluatedCount==0,"diagnostics distinguish assessed unreachable from zero eligible");
        selector.Reset();var m=Mob(1,14,8);selector.Update(new[]{m},1,center,center,settings);selector.Skip(m.Id,Now,true);
        Check(Run(selector,center,grid)==TargetSearchResult.BudgetDeferred,"budget backoff is not empty");
        Check(selector.KnownEligibleCount==1 && selector.DeferredCount(Now)==1 && selector.UnreachableCount(Now)==0,"budget diagnostic does not claim unreachable");
        Check(selector.Step(Now.AddSeconds(2),center,grid,1,1)!=TargetSearchResult.NoEligibleKnownTarget,"budget expiry retries known target");
        selector.Reset();selector.Update(new[]{m},1,center,center,settings);
        var search=new NavigationSearch(center,new[]{new Point(13,8)},20,20,grid.CanEnter){MaxExpandedNodes=0};
        Field(selector,"search",search);Field(selector,"evaluating",m);
        Check(Run(selector,center,grid)==TargetSearchResult.BudgetDeferred,"actual node budget cannot become unreachable");
        selector.Reset();center=new Point(5,5);settings.Radius=12;
        selector.Update(new[]{Mob(1,3,3),Mob(2,5,3),Mob(3,7,3),Mob(4,10,5)},1,center,center,settings);
        grid=new NavigationGrid(20,20,p=>p.Y==5,null,null);
        Check(Run(selector,center,grid)==TargetSearchResult.TargetFound && selector.Target.Id==4,"fourth candidate survives first three failures");
        Check(selector.LastExpandedNodes<=4096,"batch node budget");
        selector.Reset(); selector.Update(new[]{Mob(1,10,8),Mob(2,8,12)},1,center,center,settings);
        Check(Run(selector,center,new NavigationGrid(20,20,p=>p.X!=9 || p.Y<5 || p.Y>11,null,null))==TargetSearchResult.TargetFound && selector.Target.Id==2,"compare actual path cost within nearest candidate batch");
        selector.Reset();m=Mob(1,8,5);selector.Update(new[]{m},1,center,center,settings);selector.Skip(1,Now);
        Check(Run(selector,center,grid)==TargetSearchResult.TemporarilyUnreachable,"skip TTL");
        Check(selector.Step(Now.AddSeconds(6),center,grid,1,1)==TargetSearchResult.TargetFound,"skip expires");
        selector.Reset();selector.Update(new[]{Mob(1,9,5)},1,center,center,settings);
        Check(Run(selector,center,new NavigationGrid(20,20,p=>true,null,null,p=>NavigationGrid.Distance(center,p)<=2))==TargetSearchResult.TemporarilyUnreachable,"area constraint applies to goals");
    }
    private static void Receipts()
    {
        var executor=new AutomaticActionExecutor();var events=new List<AutomaticActionFeedback>();executor.Feedback+=events.Add;
        var old=executor.Coordinator.Claim(ActionOrigin.Combat);old=executor.Coordinator.Context(7,MagicType.FireBall);
        Check(executor.CanSubmit(old),"current owner may submit");
        Check(executor.ActionSent(old,AutomaticActionKind.Cast,new Point(1,1),2,Now),"actual action recorded");
        executor.Coordinator.Release(ActionOrigin.Combat);executor.Coordinator.Claim(ActionOrigin.Navigation);
        Check(!executor.CanSubmit(executor.Coordinator.Context()),"new owner waits retired cast");
        executor.Confirm(AutomaticActionKind.Cast,MagicType.FireBall,new Point(1,1),2,new uint[]{7});
        Check(!executor.Pending && events.Count==0,"receipt settles without business callbacks inside network handler");
        executor.ProcessFeedback();
        Check(!events.Last().Current,"old ACK drains without waking new owner");
        var current=executor.Coordinator.Context(8,MagicType.FireBall);executor.ActionSent(current,AutomaticActionKind.Cast,new Point(1,1),2,Now);
        executor.Confirm(AutomaticActionKind.Cast,MagicType.FireBall,new Point(1,1),2,new uint[]{9});
        executor.ProcessFeedback();
        Check(events.Last().Result==ActionFeedbackKind.Mismatch,"target mismatch rejected");
        executor.ActionSent(current,AutomaticActionKind.Attack,new Point(1,1),2,Now);executor.Tick(Now.AddMilliseconds(4999));Check(executor.Pending,"before timeout");
        executor.Tick(Now.AddSeconds(5));Check(!executor.Pending && events.Last().Result==ActionFeedbackKind.Timeout,"timeout independent from controller pause");
        executor.ActionSent(current,AutomaticActionKind.Preparation,Point.Empty,0,Now);executor.Preparation(MagicType.FireBall,false);
        executor.ProcessFeedback();
        Check(events.Last().Result==ActionFeedbackKind.Rejected,"negative preparation is not confirmation");
        var move=executor.Coordinator.Context();Check(executor.Moves.TryBegin(1,0,Point.Empty,new Point(1,0),2,1,Now),"single move gate");executor.MoveSent(move);
        executor.Coordinator.ManualIntent();Check(!executor.CanSubmit(executor.Coordinator.Context()),"manual takeover preserves pending movement");
        executor.Coordinator.Claim(ActionOrigin.Combat);Check(!executor.CanSubmit(executor.Coordinator.Context()),"combat waits navigation receipt");
        executor.Moves.Reset();executor.MoveCompleted(ActionFeedbackKind.Confirmed);executor.ProcessFeedback();Check(!events.Last().Current,"retired movement has no current owner");
        executor.ActionSent(executor.Coordinator.Context(),AutomaticActionKind.Attack,Point.Empty,0,Now);executor.MapChanged();
        Check(!executor.Pending && executor.Coordinator.MapEpoch==1 && !executor.Coordinator.IsCurrent(current),"map invalidation clears old world");
        int before=events.Count; executor.Coordinator.Claim(ActionOrigin.Combat);
        executor.ActionSent(executor.Coordinator.Context(),AutomaticActionKind.Attack,Point.Empty,0,Now);
        executor.Confirm(AutomaticActionKind.Attack,MagicType.None,Point.Empty,0);
        executor.Coordinator.Release(ActionOrigin.Combat); executor.ProcessFeedback();
        Check(events.Count==before+1 && !events.Last().Current,"ownership checked when queued feedback is consumed");
        int callbacks=0; executor.Defer(()=>{callbacks++;executor.Defer(()=>callbacks++);});
        executor.ProcessFeedback(); Check(callbacks==1,"recursive feedback waits for next drain");
        executor.ProcessFeedback(); Check(callbacks==2,"next drain consumes deferred callback");
        executor.Defer(()=>callbacks++); executor.MapChanged(); executor.ProcessFeedback();
        Check(callbacks==2,"map change discards queued old-world callbacks");
        executor.Defer(()=>executor.MapChanged()); executor.Defer(()=>callbacks++); executor.ProcessFeedback();
        Check(callbacks==2,"map change during drain safely cancels remaining callbacks");
    }
    private static void Settings()
    {
        var defaults=AutoCombatSettings.Defaults(MirClass.Wizard);Check(defaults.Radius==8 && defaults.StopHealthPercent==20 && defaults.SkipBosses && defaults.AutoPickUp,"defaults");
        Check(defaults.Primary==MagicType.ThunderBolt && defaults.Backup==MagicType.FireBall,"wizard defaults");
        var snapshot=defaults.Snapshot();defaults.Radius=12;Check(snapshot.Radius==8,"run settings independent from UI edits");
        defaults.Radius=99;defaults.StopHealthPercent=-1;defaults.Primary=MagicType.WhiteLotus;defaults.Normalize(MirClass.Wizard);
        Check(defaults.Radius==12 && defaults.StopHealthPercent==5 && defaults.Primary==MagicType.ThunderBolt,"normalization");
        Check(AutoCombatSkillPolicy.WizardAttacks.Length==6 && AutoCombatSkillPolicy.TaoistAttacks.Length==2,"attack white lists");
        Check(AutoCombatSkillPolicy.NextFlower(MagicType.FullBloom)==MagicType.WhiteLotus,"flower wraps");
        Check(AutoCombatSettingsStore.ProfileKey("Server:7000",1)==AutoCombatSettingsStore.ProfileKey(" server:7000 ",1),"endpoint normalized");
        Check(AutoCombatSettingsStore.ProfileKey("a:1",1)!=AutoCombatSettingsStore.ProfileKey("b:1",1) && AutoCombatSettingsStore.ProfileKey("a:1",1)!=AutoCombatSettingsStore.ProfileKey("a:1",2),"profile isolation");
        Check(AutoCombatSettingsStore.Save("a:1",1,defaults),"atomic create");defaults.Radius=6;Check(AutoCombatSettingsStore.Save("a:1",1,defaults),"atomic replacement");
        Check(AutoCombatSettingsStore.Load("a:1",1,MirClass.Wizard).Radius==6,"round trip");
        defaults.AutoPickUp=false;Check(AutoCombatSettingsStore.Save("a:1",1,defaults),"save pickup toggle");
        Check(!AutoCombatSettingsStore.Load("a:1",1,MirClass.Wizard).AutoPickUp,"pickup toggle persists");
        var file=AutoCombatSettingsStore.FileName("a:1",1);var json=File.ReadAllText(file);
        File.WriteAllText(file,"{\"SchemaVersion\":1,\"Class\":"+(int)MirClass.Wizard+"}");
        Check(AutoCombatSettingsStore.Load("a:1",1,MirClass.Wizard).AutoPickUp,"old profile enables pickup by default");
        Check(!json.Contains("Center") && !json.Contains("Enabled") && !json.Contains("Target"),"runtime state never persisted");
        File.WriteAllText(file,"{broken");Check(AutoCombatSettingsStore.Load("a:1",1,MirClass.Wizard).Radius==8,"corrupt JSON fallback");
        File.WriteAllText(file,"{\"SchemaVersion\":2}");Check(AutoCombatSettingsStore.Load("a:1",1,MirClass.Wizard).Radius==8,"unknown schema fallback");
        File.WriteAllText(file,new string('a',32769));Check(AutoCombatSettingsStore.Load("a:1",1,MirClass.Wizard).Radius==8,"oversize fallback");
        Check(!Directory.GetFiles(Path.GetDirectoryName(file),"*.tmp").Any(),"temporary files cleaned");
    }
    private static int Main(){try{Selection();Receipts();Settings();Console.WriteLine("Auto combat pure behavior: "+checks+" checks passed.");return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
