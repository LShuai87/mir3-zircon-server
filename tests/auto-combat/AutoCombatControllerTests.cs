using System;
using System.Drawing;
using Client.Envir;
using Client.Models;
using Client.Models.Automation;
using Client.Models.Combat;
using Client.Scenes;
using Client.Navigation;
using Library;
internal static class AutoCombatControllerTests
{
    private static int checks, cases;
    private static void Check(bool ok,string message) { checks++; if(!ok) throw new Exception(message); }
    private sealed class World : IDisposable
    {
        public readonly GameScene Scene = new GameScene(); public readonly AutoCombatController Combat;
        public DateTime Now = new DateTime(2026,11,13,0,0,0,DateTimeKind.Utc);
        public World()
        {
            CEnvir.Connection=new TestConnection(); CEnvir.Target=new TestFocus(); CEnvir.GameUiOperationsBlocked=false; CEnvir.Now=Now;
            Combat=new AutoCombatController(Scene,()=>Now);
            Scene.Automation.Coordinator.Interrupted+=(origin,reason)=> {if(origin==ActionOrigin.Combat) Combat.Stop();};
        }
        public void Start(MirClass type=MirClass.Warrior)
        { Scene.User.Class=type; Check(Combat.Start(AutoCombatSettings.Defaults(type)),"start"); }
        public void Step(int milliseconds=150) { Now=Now.AddMilliseconds(milliseconds); CEnvir.Now=Now; Combat.Tick(); }
        public MonsterObject Add(uint id,int x,int y)
        {var m=new MonsterObject{ObjectID=id,CurrentLocation=new Point(x,y)}; Scene.MapControl.Objects.Add(m); Combat.ObjectsChanged(); return m;}
        public ItemObject Drop(uint id,int x,int y)
        {var item=new ItemObject{ObjectID=id,CurrentLocation=new Point(x,y)};Scene.MapControl.Objects.Add(item);Combat.ObjectsChanged();return item;}
        public void Until(Func<bool> result) {for(int i=0;i<100 && !result();i++) Step(); Check(result(),"expected transition; state="+Combat.State+" status="+Combat.StatusText);}
        public void MoveAck()
        { Scene.User.CurrentLocation=Scene.CombatActions.LastDestination; Scene.Automation.Moves.Reset(); Scene.Automation.MoveCompleted(ActionFeedbackKind.Confirmed); }
        public void Dispose() { Combat.Dispose(); }
    }
    private static void Run(string name,Action test) {test(); cases++; Console.WriteLine("PASS "+name);}
    private static int Main()
    {
        try
        {
            Run("run straight routes and fall back when restricted",()=>{using(var w=new World()){
                w.Start();w.Add(1,38,32);w.Until(()=>w.Scene.CombatActions.MoveCount==1);
                Check(w.Scene.CombatActions.LastDistance==2,"straight chase runs two tiles");
                w.Step();Check(w.Scene.CombatActions.MoveCount==1,"run waits for matching movement receipt");
            }using(var w=new World()){
                w.Scene.MapControl.NavigationStepLimit=1;w.Start();w.Add(1,38,32);w.Until(()=>w.Scene.CombatActions.MoveCount==1);
                Check(w.Scene.CombatActions.LastDistance==1,"run restriction falls back to walking");
            }});
            Run("pickup approaches by running and waits for server disappearance",()=>{using(var w=new World()){
                w.Start();var item=w.Drop(100,36,32);w.Until(()=>w.Scene.CombatActions.MoveCount==1);
                Check(w.Combat.State==AutoCombatState.Looting && w.Scene.CombatActions.LastDistance==2,"loot route runs");
                for(int i=0;i<10 && w.Scene.CombatActions.PickUpCount==0;i++){if(w.Scene.Automation.Moves.Pending)w.MoveAck();w.Step();}
                Check(w.Scene.User.CurrentLocation==item.CurrentLocation && w.Scene.CombatActions.PickUpCount==1,"normal pickup sent on item cell");
                w.Step(600);Check(w.Scene.CombatActions.PickUpCount==1 && w.Scene.MapControl.Objects.Contains(item),"no speculative pickup or rapid repeat");
                w.Scene.MapControl.Objects.Remove(item);w.Combat.ObjectsChanged();var mob=w.Add(1,37,32);
                w.Until(()=>w.Scene.CombatActions.AttackCount==1);Check(w.Combat.Target==mob,"object removal resumes combat");
            }});
            Run("finish current monster before picking up",()=>{using(var w=new World()){
                w.Start();var mob=w.Add(1,33,32);w.Until(()=>w.Scene.CombatActions.AttackCount==1);w.Drop(100,32,32);
                w.Scene.Automation.Confirm(AutomaticActionKind.Attack,MagicType.None,w.Scene.User.CurrentLocation,0);w.Step();
                Check(w.Scene.CombatActions.AttackCount==2 && w.Scene.CombatActions.PickUpCount==0,"current fight retains priority");
                mob.Dead=true;w.Scene.Automation.Confirm(AutomaticActionKind.Attack,MagicType.None,w.Scene.User.CurrentLocation,0);
                w.Until(()=>w.Scene.CombatActions.PickUpCount==1);Check(w.Combat.Active,"loot starts after target death");
            }});
            Run("failed pickup backs off and combat continues",()=>{using(var w=new World()){
                w.Start();w.Drop(100,32,32);w.Until(()=>w.Scene.CombatActions.PickUpCount==1);
                w.Step(750);Check(w.Scene.CombatActions.PickUpCount==2,"second attempt after response window");
                var mob=w.Add(1,33,32);w.Step(750);w.Until(()=>w.Scene.CombatActions.AttackCount==1);
                Check(w.Scene.CombatActions.PickUpCount==2 && w.Combat.Target==mob,"unconfirmed item skipped without halting combat");
                mob.Dead=true;w.Scene.Automation.Confirm(AutomaticActionKind.Attack,MagicType.None,w.Scene.User.CurrentLocation,0);w.Step(1000);
                Check(w.Scene.CombatActions.PickUpCount==2,"failed item stays on cooldown");
                w.Step(10000);w.Until(()=>w.Scene.CombatActions.PickUpCount==3);Check(w.Combat.Active,"failed item may retry later");
            }});
            Run("pickup disabled, out of radius and unreachable drops",()=>{using(var w=new World()){
                var config=AutoCombatSettings.Defaults(MirClass.Warrior);config.AutoPickUp=false;Check(w.Combat.Start(config),"start without pickup");w.Drop(100,32,32);w.Step();w.Step(1100);
                Check(w.Scene.CombatActions.PickUpCount==0 && w.Scene.CombatActions.MoveCount==0,"unchecked pickup sends nothing");
            }using(var w=new World()){
                w.Start();w.Drop(100,41,32);w.Step();w.Step(1100);Check(w.Scene.CombatActions.MoveCount==0,"outside radius ignored");
                w.Drop(101,34,32);w.Scene.Navigation.Walls.Add(new Point(34,32));var mob=w.Add(1,33,32);
                w.Until(()=>w.Scene.CombatActions.AttackCount==1);Check(w.Combat.Target==mob && w.Scene.CombatActions.PickUpCount==0,"unreachable loot skipped for combat");
            }});
            Run("pickup radius and modal pause",()=>{using(var w=new World()){
                w.Start();w.Scene.User.Stats[Stat.PickUpRadius]=2;w.Drop(100,34,32);w.Scene.ConfigBox.IsVisible=true;w.Step();
                Check(w.Scene.CombatActions.PickUpCount==0,"modal prevents pickup");w.Scene.ConfigBox.IsVisible=false;w.Until(()=>w.Scene.CombatActions.PickUpCount==1);
                Check(w.Scene.CombatActions.MoveCount==0,"server pickup radius avoids needless movement");
                w.Combat.Stop();w.Step(2000);Check(w.Scene.CombatActions.PickUpCount==1,"stop prevents further pickup");
            }});
            Run("disappearing loot and manual takeover retire pickup intent",()=>{using(var w=new World()){
                w.Start();var item=w.Drop(100,36,32);w.Until(()=>w.Scene.Automation.Moves.Pending);
                w.Scene.MapControl.Objects.Remove(item);w.MoveAck();var mob=w.Add(1,w.Scene.User.CurrentLocation.X+1,w.Scene.User.CurrentLocation.Y);
                w.Until(()=>w.Scene.CombatActions.AttackCount==1);
                Check(w.Scene.CombatActions.PickUpCount==0 && w.Combat.Target==mob,"removed drop cancels pickup after pending move");
            }using(var w=new World()){
                w.Start();w.Drop(100,32,32);w.Until(()=>w.Scene.CombatActions.PickUpCount==1);
                w.Scene.Automation.Coordinator.ManualIntent();w.Step(20000);
                Check(!w.Combat.Active && w.Scene.CombatActions.PickUpCount==1,"manual takeover cannot resume delayed pickup");
            }});
            Run("empty confirmation, waiting and object wake",()=>{using(var w=new World()){
                w.Start(); w.Step(0); Check(w.Combat.State==AutoCombatState.Searching,"empty is initially unconfirmed");
                w.Step(999); Check(w.Combat.State==AutoCombatState.Searching,"empty boundary before confirmation");
                w.Step(101); Check(w.Combat.State==AutoCombatState.Waiting,"confirmed empty waits");
                w.Add(1,33,32); w.Until(()=>w.Scene.CombatActions.AttackCount==1); Check(w.Combat.State==AutoCombatState.Fighting,"new monster wakes waiting");
                w.Step(1000); Check(w.Scene.CombatActions.AttackCount==1,"pending ACK prevents repeat");
            }});
            Run("target death switches without mouse input",()=>{using(var w=new World()){
                w.Start();var first=w.Add(1,33,32);var second=w.Add(2,32,33);w.Until(()=>w.Scene.CombatActions.AttackCount==1);
                w.Scene.Automation.Confirm(AutomaticActionKind.Attack,MagicType.None,w.Scene.User.CurrentLocation,0);
                first.Dead=true;w.Combat.ObjectsChanged();w.Until(()=>w.Scene.CombatActions.AttackCount==2);
                Check(w.Combat.Target==second,"dead target cannot remain locked");
            }});
            Run("chase moves only after real executor receipt",()=>{using(var w=new World()){
                w.Start();w.Add(1,36,32);w.Until(()=>w.Scene.CombatActions.MoveCount==1);var start=w.Scene.User.CurrentLocation;
                w.Step(1000);Check(w.Scene.CombatActions.MoveCount==1 && w.Scene.User.CurrentLocation==start,"no speculative position or duplicate move");
                for(int i=0;i<8 && w.Scene.CombatActions.AttackCount==0;i++){if(w.Scene.Automation.Moves.Pending)w.MoveAck();w.Step();}
                Check(w.Scene.CombatActions.AttackCount==1,"approach becomes melee");
            }});
            Run("wizard without attack spells approaches and uses normal attack",()=>{using(var w=new World()){
                w.Scene.CombatActions.Skills.Clear();w.Scene.CombatActions.Skills.Add(MagicType.MagicShield);
                w.Start(MirClass.Wizard);var target=w.Add(1,38,32);
                w.Until(()=>w.Scene.CombatActions.MoveCount==1);
                Check(w.Scene.CombatActions.AttackCount==0 && w.Scene.CombatActions.CastCount==0,"no attack from spell range without spells");
                for(int i=0;i<20 && w.Scene.CombatActions.AttackCount==0;i++){if(w.Scene.Automation.Moves.Pending)w.MoveAck();w.Step();}
                Check(w.Scene.CombatActions.MoveCount>0 && w.Scene.CombatActions.AttackCount==1,"wizard moves and attacks without learned attack spells");
                Check(NavigationGrid.Distance(w.Scene.User.CurrentLocation,target.CurrentLocation)==1 && w.Scene.CombatActions.CastCount==0,"normal attack requires adjacency and sends no spell");
            }});
            Run("wizard with only a learned backup keeps ranged casting",()=>{using(var w=new World()){
                w.Scene.CombatActions.Skills.Clear();w.Scene.CombatActions.Skills.Add(MagicType.FireBall);
                w.Start(MirClass.Wizard);w.Add(1,38,32);w.Until(()=>w.Scene.CombatActions.CastCount==1);
                Check(w.Scene.CombatActions.LastCast==MagicType.FireBall && w.Scene.CombatActions.MoveCount==0 && w.Scene.CombatActions.AttackCount==0,"learned backup remains ranged");
            }});
            Run("taoist without attack spells still requires a spell",()=>{using(var w=new World()){
                w.Scene.CombatActions.Skills.Clear();w.Scene.User.Class=MirClass.Taoist;
                Check(!w.Combat.Start(AutoCombatSettings.Defaults(MirClass.Taoist)) && w.Combat.StopReason==AutoCombatStopReason.Resources,"taoist startup policy is preserved");
            }});
            Run("empty return reaches center and waits",()=>{using(var w=new World()){
                w.Start();var center=w.Combat.Center;w.Scene.User.CurrentLocation=new Point(35,32);w.Step(0);w.Step(1100);
                w.Until(()=>w.Scene.Automation.Moves.Pending);
                for(int i=0;i<12 && w.Combat.State!=AutoCombatState.Waiting;i++){if(w.Scene.Automation.Moves.Pending)w.MoveAck();w.Step();}
                Check(w.Combat.State==AutoCombatState.Waiting && w.Scene.User.CurrentLocation==center,"return waits at actual center");
            }});
            Run("return interrupted by monster after pending movement settles",()=>{using(var w=new World()){
                w.Start();w.Scene.User.CurrentLocation=new Point(35,32);w.Step(0);w.Step(1100);w.Until(()=>w.Scene.Automation.Moves.Pending);
                w.Add(1,34,33);w.Step();Check(w.Scene.CombatActions.AttackCount==0,"new target waits pending return move");
                w.MoveAck();for(int i=0;i<12 && w.Scene.CombatActions.AttackCount==0;i++){if(w.Scene.Automation.Moves.Pending)w.MoveAck();w.Step();}Check(w.Combat.State==AutoCombatState.Fighting && w.Scene.CombatActions.AttackCount==1,"return switches to combat");
            }});
            Run("resource wait freezes across modal pause and recovers",()=>{using(var w=new World()){
                w.Start(MirClass.Wizard);w.Add(1,34,32);
                foreach(var m in AutoCombatSkillPolicy.WizardAttacks)w.Scene.CombatActions.RejectMagic[m]=CombatRejection.Mana;
                w.Until(()=>w.Combat.State==AutoCombatState.ResourceWait);w.Scene.ConfigBox.IsVisible=true;w.Step(0);w.Step(20000);
                Check(w.Combat.Active && w.Combat.State==AutoCombatState.Paused,"resource deadline frozen");
                w.Scene.ConfigBox.IsVisible=false;w.Step();Check(w.Combat.State==AutoCombatState.ResourceWait,"resume wait");
                w.Scene.CombatActions.RejectMagic.Clear();w.Step();Check(w.Scene.CombatActions.CastCount==1 && w.Combat.State==AutoCombatState.Fighting,"resource recovery casts");
            }});
            Run("resource timeout and cooldown distinction",()=>{using(var w=new World()){
                w.Start(MirClass.Wizard);w.Add(1,34,32);
                foreach(var m in AutoCombatSkillPolicy.WizardAttacks)w.Scene.CombatActions.RejectMagic[m]=CombatRejection.Cooldown;
                w.Until(()=>w.Combat.State==AutoCombatState.Fighting);w.Step(11000);Check(w.Combat.Active && w.Scene.CombatActions.AttackCount==0 && w.Scene.CombatActions.MoveCount==0,"cooldown keeps ranged mode without melee fallback");
                foreach(var m in AutoCombatSkillPolicy.WizardAttacks)w.Scene.CombatActions.RejectMagic[m]=CombatRejection.Mana;
                w.Step();w.Step(9999);Check(w.Combat.Active,"resource deadline before boundary");w.Step(101);
                Check(!w.Combat.Active && w.Combat.StopReason==AutoCombatStopReason.Resources && w.Scene.CombatActions.AttackCount==0 && w.Scene.CombatActions.MoveCount==0,"resource timeout stops without melee fallback");
            }});
            Run("ranged backup is selected when primary lacks mana",()=>{using(var w=new World()){
                w.Start(MirClass.Wizard);w.Add(1,34,32);w.Scene.CombatActions.RejectMagic[MagicType.ThunderBolt]=CombatRejection.Mana;
                w.Until(()=>w.Scene.CombatActions.CastCount==1);Check(w.Scene.CombatActions.LastCast==MagicType.FireBall,"legal backup selected");
            }});
            Run("three-second return obstruction watchdog",()=>{using(var w=new World()){
                w.Start();w.Scene.User.CurrentLocation=new Point(35,32);w.Scene.CombatActions.DeclineMove=true;
                w.Step(0);w.Step(1100);w.Until(()=>w.Combat.State==AutoCombatState.Returning);
                w.Scene.Navigation.BlockNextStep=true;w.Step();w.Step(2999);
                Check(w.Combat.Active,"obstruction before boundary");w.Step(101);
                Check(!w.Combat.Active && w.Combat.StopReason==AutoCombatStopReason.ReturnBlocked,"no-progress deadline works through normal Tick");
            }});
            Run("unreachable monsters never count as empty",()=>{using(var w=new World()){
                w.Start();w.Add(1,37,32);
                for(int x=0;x<64;x++)w.Scene.Navigation.Walls.Add(new Point(34,x));
                w.Until(()=>w.Combat.SearchResult==TargetSearchResult.TemporarilyUnreachable);w.Step(1100);
                Check(w.Combat.State==AutoCombatState.Searching,"unreachable remains search state");
            }});
            Run("focus pause revalidates and rejects dead target",()=>{using(var w=new World()){
                w.Start();CEnvir.Target.ContainsFocus=false;var mob=w.Add(1,33,32);w.Step();Check(w.Combat.State==AutoCombatState.Paused,"focus pause");
                mob.Dead=true;CEnvir.Target.ContainsFocus=true;w.Step();Check(w.Combat.SearchResult==TargetSearchResult.NoEligibleKnownTarget && w.Scene.CombatActions.AttackCount==0,"resume revalidates");
            }});
            Run("manual takeover and retired timeout cannot restart combat",()=>{using(var w=new World()){
                w.Start();w.Add(1,33,32);w.Until(()=>w.Scene.CombatActions.AttackCount==1);
                w.Scene.Automation.Coordinator.ManualIntent();Check(!w.Combat.Active && w.Scene.Automation.Pending,"manual stops without erasing sent receipt");
                w.Now=w.Now.AddSeconds(6);w.Scene.Automation.Tick(w.Now);w.Step();Check(!w.Combat.Active && !w.Scene.Automation.Pending,"retired timeout stays stopped");
            }});
            Run("paused combat still receives action timeout",()=>{using(var w=new World()){
                w.Start();w.Add(1,33,32);w.Until(()=>w.Scene.CombatActions.AttackCount==1);
                w.Scene.ConfigBox.IsVisible=true;w.Step();w.Now=w.Now.AddSeconds(5);w.Scene.Automation.Tick(w.Now);
                Check(!w.Combat.Active && w.Combat.StopReason==AutoCombatStopReason.ActionTimeout,"network timeout independent of pause");
            }});
            Run("map invalidation stops and clears old feedback",()=>{using(var w=new World()){
                w.Start();w.Scene.Automation.MapChanged();w.Step();Check(!w.Combat.Active && w.Combat.StopReason==AutoCombatStopReason.MapChanged,"map epoch stops");
            }});
            Run("start in a safe zone and cast at a wild monster",()=>{using(var w=new World()){
                w.Scene.User.InSafeZone=true;w.Start(MirClass.Wizard);var mob=w.Add(1,36,32);
                w.Until(()=>w.Scene.CombatActions.CastCount==1);
                Check(w.Combat.Active && w.Combat.Target==mob && w.Scene.CombatActions.MoveCount==0,"safe-zone start still selects and casts at a wild monster in range");
            }});
            Run("cross into a safe zone while chasing and keep hunting",()=>{using(var w=new World()){
                w.Start();var center=w.Combat.Center;var mob=w.Add(1,38,32);
                w.Until(()=>w.Scene.CombatActions.MoveCount==1);w.MoveAck();w.Scene.User.InSafeZone=true;
                w.Until(()=>w.Scene.CombatActions.MoveCount==2);w.MoveAck();
                w.Until(()=>w.Scene.CombatActions.MoveCount==3);w.MoveAck();
                w.Until(()=>w.Scene.CombatActions.AttackCount==1);
                Check(w.Combat.Active && w.Combat.Center==center && w.Combat.Target==mob,"entering a safe zone keeps the same hunt and target");
            }});
            Run("fatal environment conditions stop without automatic restart",()=>{
                Action<World>[] changes={w=>w.Scene.User.CurrentHP=20,w=>w.Scene.User.Dead=true,w=>w.Scene.User.Horse=(HorseType)1,w=>w.Scene.User.AttackMode=(AttackMode)1,w=>CEnvir.Connection.Connected=false,w=>w.Scene.User.CurrentLocation=new Point(43,32)};
                AutoCombatStopReason[] reasons={AutoCombatStopReason.LowHealth,AutoCombatStopReason.Dead,AutoCombatStopReason.Mounted,AutoCombatStopReason.AttackMode,AutoCombatStopReason.Disconnected,AutoCombatStopReason.Displaced};
                for(int i=0;i<changes.Length;i++)using(var w=new World()){w.Start();changes[i](w);w.Step();Check(!w.Combat.Active && w.Combat.StopReason==reasons[i],"environment stop "+reasons[i]);w.Scene.User.CurrentHP=100;w.Step();Check(!w.Combat.Active,"no automatic restart");}
            });
            Console.WriteLine("AutoCombat controller headless: "+cases+" cases, "+checks+" assertions; actual controller/search/executor, scene and transport adapters, no window or D3D.");return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
