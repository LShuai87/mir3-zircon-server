// Scene/transport adapters only. The actual controller, selector, search and receipt executor are compiled unchanged.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Client.Models.Automation;
using Client.Models.Combat;
using Client.Navigation;
using Library;
namespace Client.Envir
{
    public static class CEnvir
    {
        public static DateTime Now;
        public static bool GameUiOperationsBlocked;
        public static TestConnection Connection = new TestConnection();
        public static TestFocus Target = new TestFocus();
    }
    public sealed class TestConnection { public bool Connected = true, Disconnecting; }
    public sealed class TestFocus { public bool ContainsFocus = true; }
}
namespace Client.Models
{
    public sealed class TestMonsterInfo { public bool IsBoss; public int AI; }
    public sealed class MonsterObject
    {
        public uint ObjectID; public Point CurrentLocation; public bool Visible = true, Dead;
        public string PetOwner, Name = "test monster"; public object CompanionObject;
        public TestMonsterInfo MonsterInfo = new TestMonsterInfo();
    }
    public sealed class TestUser
    {
        public Point CurrentLocation = new Point(32,32); public bool Dead, InSafeZone;
        public HorseType Horse; public AttackMode AttackMode = AttackMode.Peace; public MirClass Class;
        public int CurrentHP = 100; public object MagicAction;
        public Dictionary<Stat,int> Stats = new Dictionary<Stat,int>{{Stat.Health,100}};
    }
}
namespace Client.Scenes
{
    public sealed class TestControl { public bool IsVisible, Modal; }
    public sealed class TestConfig { public bool IsVisible; public TestControl KeyBindWindow = new TestControl(); }
    public sealed class TestMapInfo { public int Index = 1; }
    public sealed class TestMap
    {
        public object Cells = new object(); public TestMapInfo MapInfo = new TestMapInfo();
        public List<Client.Models.MonsterObject> Objects = new List<Client.Models.MonsterObject>();
        public MouseButtons MapButtons; public bool Mining;
    }
    public sealed class GameScene
    {
        public Client.Models.TestUser User = new Client.Models.TestUser(); public bool Observer, IsEnabled = true, AutoRun, CanRun;
        public uint NPCID; public List<TestControl> Controls = new List<TestControl>();
        public TestConfig ConfigBox = new TestConfig(); public TestMap MapControl = new TestMap();
        public object TargetObject, MagicObject;
        public AutomaticActionExecutor Automation = new AutomaticActionExecutor();
        public TestNavigation Navigation; public TestActions CombatActions; public TestSkills AutoSkills = new TestSkills();
        public GameScene() { Navigation = new TestNavigation(this); CombatActions = new TestActions(this); }
    }
    public sealed class TestNavigation
    {
        private readonly GameScene scene; public bool BlockNextStep;
        public HashSet<Point> Walls = new HashSet<Point>();
        public TestNavigation(GameScene scene) { this.scene=scene; }
        public void Cancel() { }
        public bool CanCombatEnter(Point p) => !BlockNextStep && !Walls.Contains(p);
        public NavigationGrid CreateGrid(Func<Point,bool> constraint) => new NavigationGrid(64,64,p=>!Walls.Contains(p),null,
            new HashSet<Point>(scene.MapControl.Objects.FindAll(m=>m.Visible && !m.Dead).ConvertAll(m=>m.CurrentLocation)),constraint);
    }
    public sealed class TestSkills
    {
        public void Reset() { }
        public bool Tick(AutoCombatSettings settings,bool hunting) => false;
        public MagicType Melee(AutoCombatSettings settings) => MagicType.None;
    }
    public sealed class TestActions
    {
        private readonly GameScene scene;
        public bool BusyOverride, DeclineMove;
        public int AttackCount, CastCount, MoveCount;
        public MagicType LastCast; public Point LastDestination;
        public HashSet<MagicType> Skills = new HashSet<MagicType>(AutoCombatSkillPolicy.WizardAttacks);
        public Dictionary<MagicType,CombatRejection> RejectMagic = new Dictionary<MagicType,CombatRejection>();
        public TestActions(GameScene scene) { this.scene=scene; }
        public bool Busy => BusyOverride || scene.Automation.Pending;
        public object Learned(MagicType type) => Skills.Contains(type) ? (object)type : null;
        public CombatRejection CheckMagic(object magic,bool material=false)
        { CombatRejection reason; return magic==null ? CombatRejection.NoSkill : RejectMagic.TryGetValue((MagicType)magic,out reason) ? reason : CombatRejection.None; }
        public ActionSubmission Move(Point destination,ActionContext context)
        {
            if(Busy || DeclineMove) return ActionSubmission.Busy;
            if(!scene.Automation.Moves.TryBegin(context.Session,context.MapEpoch,scene.User.CurrentLocation,destination,0,1,Client.Envir.CEnvir.Now)) return ActionSubmission.Busy;
            scene.Automation.MoveSent(context); LastDestination=destination; MoveCount++; return ActionSubmission.Sent;
        }
        public ActionSubmission Attack(Client.Models.MonsterObject target,MagicType magic,ActionContext context)
        { if(Busy) return ActionSubmission.Busy; scene.Automation.ActionSent(context,AutomaticActionKind.Attack,scene.User.CurrentLocation,0,Client.Envir.CEnvir.Now); AttackCount++; return ActionSubmission.Sent; }
        public ActionSubmission Cast(MagicType magic,Client.Models.MonsterObject target,ActionContext context)
        { if(Busy) return ActionSubmission.Busy; scene.Automation.ActionSent(context,AutomaticActionKind.Cast,scene.User.CurrentLocation,0,Client.Envir.CEnvir.Now); CastCount++; LastCast=magic; return ActionSubmission.Sent; }
        public ActionSubmission Prepare(MagicType magic,ActionContext context) => ActionSubmission.PreparedLocal;
    }
}
