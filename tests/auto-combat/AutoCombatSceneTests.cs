using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Windows.Forms;
using Client;
using Client.Controls;
using Client.Envir;
using Client.Models;
using Client.Models.Automation;
using Client.Models.Combat;
using Client.Scenes;
using Client.Scenes.Views;
using Library;
using Library.SystemModels;
using C = Library.Network.ClientPackets;
using S = Library.Network.ServerPackets;
using SlimDX.Direct3D9;

internal static class AutoCombatSceneTests
{
    [STAThread] private static int Main(string[] args) => OfficialUiFullSceneTests.RunAutoCombat(args);
}
internal static partial class OfficialUiFullSceneTests
{
    private static void ReadyActions(GameScene scene)
    {
        scene.User.NextActionTime = scene.User.ServerTime = scene.User.AttackTime = scene.User.NextMagicTime = scene.User.MoveTime = DateTime.MinValue;
        scene.User.ActionQueue.Clear();
        scene.User.SetFrame(new ObjectAction(MirAction.Standing, scene.User.Direction, scene.User.CurrentLocation));
        scene.MoveFrame = true;
    }
    private static ClientUserMagic Learn(GameScene scene, MagicType type)
    {
        var info = Globals.MagicInfoList.CreateNewObject();
        info.Magic = type; info.Name = type.ToString(); info.NeedLevel1 = 1; info.BaseCost = 5;
        var magic = new ClientUserMagic { Info = info, Level = 1 };
        scene.User.Magics[info] = magic;
        return magic;
    }
    private static MonsterObject Mob(GameScene scene, uint id, Point location)
    {
        var info = Globals.MonsterInfoList.CreateNewObject(); info.MonsterName = "测试怪" + id; info.AI = 0;
        return new MonsterObject(new S.ObjectMonster { ObjectID = id, MonsterIndex = info.Index, Location = location,
            Direction = MirDirection.Up, Buffs = new List<BuffType>(), PetOwner = "", NameColour = Color.White });
    }
    private static void QueueClear(CConnection connection) { Library.Network.Packet packet; while(connection.SendList.TryDequeue(out packet)) {} }
    private static MouseEventArgs Pointer(Point p, MouseButtons button=MouseButtons.Left) => new MouseEventArgs(button,1,p.X,p.Y,0);
    private static void FloatingClick(GameScene scene)
    {
        var button=scene.AutoCombatButton; var p=new Point(button.DisplayArea.X+button.Size.Width/2,button.DisplayArea.Y+button.Size.Height/2);
        scene.OnMouseMove(Pointer(p,MouseButtons.None));
        Check(DXControl.MouseControl==button,"Floating button receives scene hit testing");
        scene.OnMouseDown(Pointer(p)); scene.OnMouseClick(Pointer(p)); scene.OnMouseUp(Pointer(p));
    }
    private static void FloatingFrame(GameScene scene, string output, DateTime now)
    {
        // Freeze only the visual clock; processing combat would advance its gameplay state.
        CEnvir.Now=now;
        DXManager.Device.Clear(ClearFlags.Target,Color.Black,1,0);
        DXManager.Device.BeginScene(); DXManager.Sprite.Begin(SpriteFlags.AlphaBlend);
        try { scene.Draw(); } finally { DXManager.Sprite.End(); DXManager.Device.EndScene(); }
        Surface.ToFile(DXManager.MainSurface,output,ImageFileFormat.Png);
        DXManager.Device.Present();
    }
    private static int FloatingPixelChanges(string first,string second,Rectangle area)
    {
        int changes=0;
        using(var a=new Bitmap(first)) using(var b=new Bitmap(second))
            for(int y=area.Top;y<area.Bottom;y++) for(int x=area.Left;x<area.Right;x++)
                if(a.GetPixel(x,y)!=b.GetPixel(x,y)) changes++;
        return changes;
    }
    private static void FloatingButton(GameScene scene,CConnection connection,TargetForm form,string evidence)
    {
        scene.AutoPotionBox.Visible=false;
        var button=scene.AutoCombatButton; var initial=button.Location;
        Check(button.IsVisible && button.Caption=="自动" && button.Parent==scene,"Floating shortcut starts visible and off");
        Check(!button.IsMouseOver(button.DisplayArea.Location),"Transparent circular corners do not block world input");
        Check(button.Size==new Size(40,40),"Reference artwork keeps the shop button proportions");
        var normal=Path.Combine(evidence,"floating-normal.png"); var hover=Path.Combine(evidence,"floating-hover.png");
        scene.OnMouseMove(Pointer(new Point(button.DisplayArea.X-10,button.DisplayArea.Y-10),MouseButtons.None));
        Render(scene,normal);
        var visualCenter=new Point(button.DisplayArea.X+button.Size.Width/2,button.DisplayArea.Y+button.Size.Height/2);
        scene.OnMouseMove(Pointer(visualCenter,MouseButtons.None)); Render(scene,hover);
        Check(!scene.AutoCombat.Active && FloatingPixelChanges(normal,hover,button.DisplayArea)>100,"Hover displays the supplied highlight artwork without starting combat");
        FloatingClick(scene);
        var flashStart=CEnvir.Now;
        var bright=Path.Combine(evidence,"floating-blink-bright.png"); var dim=Path.Combine(evidence,"floating-blink-dim.png");
        var repeat=Path.Combine(evidence,"floating-blink-repeat.png");
        FloatingFrame(scene,bright,flashStart);
        FloatingFrame(scene,dim,flashStart.AddMilliseconds(450));
        FloatingFrame(scene,repeat,flashStart.AddMilliseconds(900));
        Check(FloatingPixelChanges(hover,bright,button.DisplayArea)==0,"Activation begins with the supplied hover frame");
        Check(FloatingPixelChanges(bright,dim,button.DisplayArea)>100 && FloatingPixelChanges(normal,dim,button.DisplayArea)==0,"Enabled combat flashes to the normal frame even while hovered");
        Check(FloatingPixelChanges(bright,repeat,button.DisplayArea)==0 && scene.AutoCombat.Active,"Flash cycle repeats without changing combat state");
        Check(scene.AutoCombat.Active && button.Caption=="停止" && !scene.AutoPotionBox.Visible,"One click starts combat without opening settings and shows stop action");
        Check(scene.AutoCombat.Center==scene.User.CurrentLocation,"Floating start uses current location as center");
        Check(scene.MapControl.MapButtons==MouseButtons.None && connection.SendList.IsEmpty,"Shortcut click cannot become world movement");
        Render(scene,Path.Combine(evidence,"floating-active.png"));
        scene.ConfigBox.Visible=true; scene.AutoCombat.Tick();
        Check(button.Caption=="暂停" && button.Hint.Contains("点击关闭"),"Paused combat remains stoppable and displays pause");
        Render(scene,Path.Combine(evidence,"floating-paused.png"));
        scene.ConfigBox.Visible=false; CEnvir.Now+=TimeSpan.FromMilliseconds(150); scene.AutoCombat.Tick();
        var p=new Point(button.DisplayArea.X+button.Size.Width/2,button.DisplayArea.Y+button.Size.Height/2);
        scene.OnMouseMove(Pointer(p,MouseButtons.None)); scene.OnMouseDown(Pointer(p));
        scene.OnMouseMove(Pointer(new Point(p.X-110,p.Y-45)));
        var moved=button.Location;
        Check(moved==new Point(initial.X-110,initial.Y-45),"Drag follows pointer with retained grab offset");
        scene.OnMouseMove(Pointer(p)); // Returning to the press point must still count as a drag.
        scene.OnMouseClick(Pointer(p)); scene.OnMouseUp(Pointer(p));
        Check(scene.AutoCombat.Active && button.Location==initial,"Drag returning to origin cannot toggle combat");
        Check(DXControl.FocusControl!=button && !button.IsMoving,"Release clears capture");
        Reset(new Size(1440,900)); scene.Size=new Size(1440,900);
        p=new Point(button.DisplayArea.X+button.Size.Width/2,button.DisplayArea.Y+button.Size.Height/2);
        scene.OnMouseMove(Pointer(p,MouseButtons.None)); scene.OnMouseDown(Pointer(p));
        Check(DXControl.MouseControl==button && DXControl.FocusControl==button,"Resize drag input capture: mouse="+DXControl.MouseControl?.GetType().Name+", focus="+DXControl.FocusControl?.GetType().Name+", button="+button.DisplayArea+", pointer="+p);
        var far=new Point(scene.Size.Width+500,scene.Size.Height+500);
        scene.OnMouseMove(Pointer(far)); scene.OnMouseClick(Pointer(far)); scene.OnMouseUp(Pointer(far));
        Check(button.Location==new Point(scene.Size.Width-button.Size.Width,scene.Size.Height-button.Size.Height),"Drag clamps at viewport lower right: "+button.Location+", scene="+scene.Size+", moving="+button.IsMoving);
        Check(scene.AutoCombat.Active && connection.SendList.IsEmpty && scene.MapControl.MapButtons==MouseButtons.None,"Active drag does not interrupt combat or send movement");
        Reset(new Size(1024,768)); scene.Size=new Size(1024,768);
        Check(new Rectangle(Point.Empty,scene.Size).Contains(new Rectangle(button.Location,button.Size)),"Resolution shrink keeps entire floating button reachable");
        p=new Point(button.DisplayArea.X+button.Size.Width/2,button.DisplayArea.Y+button.Size.Height/2);
        scene.OnMouseMove(Pointer(p,MouseButtons.None)); scene.OnMouseDown(Pointer(p));
        scene.OnMouseMove(Pointer(new Point(-500,-500))); scene.OnMouseUp(Pointer(new Point(-500,-500)));
        Check(button.Location==Point.Empty && scene.AutoCombat.Active,"Drag clamps at viewport upper left without toggle");
        Reset(new Size(1024,768)); scene.Size=new Size(1024,768); button.Location=initial;
        FloatingClick(scene);
        Check(!scene.AutoCombat.Active && button.Caption=="自动","Second click stops running combat immediately");
        var stopped=Path.Combine(evidence,"floating-stopped-hover.png");
        FloatingFrame(scene,stopped,CEnvir.Now.AddMilliseconds(450));
        Check(FloatingPixelChanges(hover,stopped,button.DisplayArea)==0,"Stopping restores a steady hover frame");
        scene.OnMouseMove(Pointer(new Point(button.DisplayArea.X-10,button.DisplayArea.Y-10),MouseButtons.None));
        var stoppedNormal=Path.Combine(evidence,"floating-stopped-normal.png");
        FloatingFrame(scene,stoppedNormal,CEnvir.Now.AddMilliseconds(450));
        Check(FloatingPixelChanges(normal,stoppedNormal,button.DisplayArea)==0,"Stopped shortcut restores the normal frame after pointer leave");
        p=new Point(button.DisplayArea.X+button.Size.Width/2,button.DisplayArea.Y+button.Size.Height/2);
        scene.OnMouseMove(Pointer(p,MouseButtons.None)); scene.OnMouseDown(Pointer(p));
        var offDrag=new Point(p.X-60,p.Y+40); scene.OnMouseMove(Pointer(offDrag)); scene.OnMouseClick(Pointer(offDrag)); scene.OnMouseUp(Pointer(offDrag));
        Check(!scene.AutoCombat.Active && button.Location==new Point(initial.X-60,initial.Y+40),"Dragging an inactive shortcut cannot start combat");
        button.Location=initial;
        // Jitter below threshold stays a click, with native Click-before-Up ordering.
        p=new Point(button.DisplayArea.X+button.Size.Width/2,button.DisplayArea.Y+button.Size.Height/2);
        scene.OnMouseMove(Pointer(p,MouseButtons.None)); scene.OnMouseDown(Pointer(p)); scene.OnMouseMove(Pointer(new Point(p.X+2,p.Y+2)));
        scene.OnMouseClick(Pointer(new Point(p.X+2,p.Y+2))); scene.OnMouseUp(Pointer(p));
        Check(scene.AutoCombat.Active && button.Location==initial,"Small click jitter does not move shortcut");
        // Direct Up-before-Click delivery consumes the same gesture at most once.
        button.OnMouseDown(Pointer(p)); button.OnMouseUp(Pointer(p)); button.OnMouseClick(Pointer(p)); button.OnMouseClick(Pointer(p));
        Check(!scene.AutoCombat.Active,"Alternate event order toggles exactly once");
        scene.OnMouseMove(Pointer(p,MouseButtons.None)); scene.OnMouseDown(Pointer(p,MouseButtons.Right));
        scene.OnMouseClick(Pointer(p,MouseButtons.Right)); scene.OnMouseUp(Pointer(p,MouseButtons.Right));
        Check(!scene.AutoCombat.Active && !button.IsMoving,"Right click cannot start or drag combat");
        scene.OnMouseDown(Pointer(p)); DXControl.FocusControl=scene.MapControl;
        button.OnMouseClick(Pointer(p));
        Check(!scene.AutoCombat.Active && !button.IsMoving,"Lost capture cancels a pending toggle");
        DXControl.FocusControl=null;
        scene.OnMouseMove(Pointer(p,MouseButtons.None)); scene.OnMouseDown(Pointer(p));
        typeof(TargetForm).GetMethod("OnDeactivate",Instance).Invoke(form,new object[]{EventArgs.Empty});
        button.OnMouseClick(Pointer(p));
        Check(!scene.AutoCombat.Active && !button.IsMoving && DXControl.FocusControl!=button,"Window deactivation releases drag and cancels click");
        scene.User.InSafeZone=true; FloatingClick(scene);
        Check(scene.AutoCombat.Active && button.Caption=="停止","Shortcut can start hunting in a safe zone");
        FloatingClick(scene);
        Check(!scene.AutoCombat.Active && button.Caption=="自动","Shortcut can stop hunting in a safe zone");
        scene.User.InSafeZone=false;
        scene.AutoPotionBox.ToggleAutoCombat(); Check(scene.AutoCombat.Active && button.Caption=="停止","Settings switch updates floating state");
        scene.AutoCombat.Stop(AutoCombatStopReason.Dead,"角色死亡，挂机已停止");
        Check(button.Caption=="自动" && button.Hint.Contains("角色死亡"),"Automatic stop refreshes shortcut state");
        var temporary=new AutoCombatFloatingButton(scene); temporary.Dispose(); scene.AutoCombat.Start(scene.AutoPotionBox.ReadCombatSettings()); scene.AutoCombat.Stop();
        Check(temporary.IsDisposed,"Disposed shortcut does not break controller notifications");
        var changed=(Delegate)typeof(AutoCombatController).GetField("Changed",Instance).GetValue(scene.AutoCombat);
        var resized=(Delegate)typeof(DXControl).GetField("SizeChanged",Instance).GetValue(scene);
        Check(!changed.GetInvocationList().Any(x=>ReferenceEquals(x.Target,temporary)) && !resized.GetInvocationList().Any(x=>ReferenceEquals(x.Target,temporary)),"Disposed shortcut releases controller and scene subscriptions");
        Render(scene,Path.Combine(evidence,"floating-off.png"));
        scene.AutoPotionBox.UpdateCombatTab(); QueueClear(connection); ReadyActions(scene);
    }
    private static void SettingsButton(GameScene scene, CConnection connection, string evidence)
    {
        var box = scene.AutoPotionBox;
        box.Location = new Point(20, 20); box.Visible = true; box.BringToFront();
        Field<DXTabControl>(box, "SupportTabControl").SelectedTab = Field<DXTab>(box, "AutoBattleTab");
        box.UpdateCombatTab();
        var button = Field<DXButton>(box, "combatStart");
        var status = Field<DXLabel>(box, "combatStatus");
        var chat = ChatTab.Tabs.First(x => x.Panel != null);
        chat.Panel.HintCheckBox.Checked = chat.Panel.SystemCheckBox.Checked = true;
        Action click = () =>
        {
            var p = new Point(button.DisplayArea.X + button.Size.Width / 2, button.DisplayArea.Y + button.Size.Height / 2);
            scene.ClickTime = DateTime.MinValue;
            scene.OnMouseMove(Pointer(p, MouseButtons.None));
            Check(DXControl.MouseControl == button, "Settings start receives scene hit testing: " + DXControl.MouseControl?.GetType().Name);
            scene.OnMouseDown(Pointer(p));
            scene.OnMouseClick(Pointer(p));
            scene.OnMouseUp(Pointer(p));
        };
        Action<string> rejected = reason =>
        {
            click();
            Check(!scene.AutoCombat.Active && button.Label.Text == "开始挂机" && status.Text.Contains(reason), "Rejected start explains: " + reason);
            Check(status.ForeColour == Color.OrangeRed, "Rejected start highlights reason: " + reason);
            var last = chat.History.Last();
            Check(last.Text.Contains("[自动战斗] 无法开始挂机：") && last.Text.Contains(reason) && (MessageType)last.Tag == MessageType.System,
                "Rejected start publishes immediate system feedback: " + reason);
        };
        click();
        Check(scene.AutoCombat.Active && button.Label.Text == "停止挂机", "Native settings click starts combat");
        Check(chat.History.Last().Text.Contains("[自动战斗] 挂机已开启") && chat.History.Last().Text.Contains("无怪时原地等待"), "Successful start explains hunting and empty-area waiting");
        Render(scene, Path.Combine(evidence, "combat-started.png"));
        click();
        Check(!scene.AutoCombat.Active && button.Label.Text == "开始挂机", "Native settings click stops combat");
        Check(chat.History.Last().Text.Contains("[自动战斗] 挂机已停止"), "Manual stop publishes immediate feedback");
        scene.User.InSafeZone = true; click();
        Check(scene.AutoCombat.Active && button.Label.Text == "停止挂机", "Settings can start hunting in a safe zone");
        click();
        scene.User.Horse = HorseType.Brown; rejected("下马");
        Render(scene, Path.Combine(evidence, "combat-start-rejected.png"));
        scene.User.InSafeZone = false; scene.User.Horse = HorseType.None;
        scene.User.AttackMode = AttackMode.All; rejected("和平模式"); scene.User.AttackMode = AttackMode.Peace;
        var health = scene.User.CurrentHP;
        scene.User.CurrentHP = 1; rejected("血量过低"); scene.User.CurrentHP = health;
        scene.User.Class = MirClass.Wizard; click();
        Check(scene.AutoCombat.Active && button.Label.Text == "停止挂机" && status.ForeColour != Color.OrangeRed, "Native settings click starts wizard without attack spells");
        Check(chat.History.Last().Text.Contains("[自动战斗] 挂机已开启"), "Wizard melee fallback reports successful start");
        click(); scene.User.Class = MirClass.Warrior;
        connection.Connected = false; rejected("连接已断开"); connection.Connected = true;
        click();
        Check(scene.AutoCombat.Active && status.ForeColour != Color.OrangeRed, "Correcting startup conditions allows native retry and clears error highlight");
        click();
        box.Visible = false;
        scene.User.Horse = HorseType.Brown; FloatingClick(scene);
        Check(!scene.AutoCombat.Active && chat.History.Last().Text.Contains("下马"), "Hidden-window shortcut publishes the same rejection feedback");
        scene.User.Horse = HorseType.None;
        QueueClear(connection); ReadyActions(scene);
    }
    private static void AutoScene(GameScene scene, CConnection connection, TargetForm form, string evidence)
    {
        var user = scene.User;
        user.InSafeZone = false; user.AttackMode = AttackMode.Peace;
        form.Show(); form.Activate(); form.Focus(); Application.DoEvents();
        Check(form.ContainsFocus, "Native test window did not acquire focus");
        FloatingButton(scene,connection,form,evidence);
        SettingsButton(scene, connection, evidence);
        var config = AutoCombatSettings.Defaults(MirClass.Warrior);
        config.BladeStorm = config.FlamingSword = config.Might = false;
        Check(scene.AutoCombat.Start(config), "Normal environment must start hunting");
        scene.AutoPotionBox.UpdateCombatTab();
        Check(!Field<DXNumberBox>(scene.AutoPotionBox,"combatRadius").IsEnabled && !scene.AutoPotionBox.AutoMightSkillCheckBox.IsEnabled,"Running combat and auxiliary settings must be locked");
        ReadyActions(scene); scene.AutoCombat.Tick();
        Check(scene.AutoCombat.SearchResult == TargetSearchResult.NoEligibleKnownTarget, "No entities must produce empty candidates");
        CEnvir.Now += TimeSpan.FromMilliseconds(1100); scene.AutoCombat.Tick();
        Check(scene.AutoCombat.State == AutoCombatState.Waiting && connection.SendList.IsEmpty, "Confirmed empty at center must wait without packets");
        scene.AutoPotionBox.Visible = true; scene.AutoPotionBox.Visible = false;
        Check(scene.AutoCombat.Active, "Closing settings must keep hunting");
        scene.ConfigBox.Visible = true; CEnvir.Now += TimeSpan.FromMilliseconds(150); scene.AutoCombat.Tick();
        Check(scene.AutoCombat.State == AutoCombatState.Paused, "Settings input must pause combat");
        scene.ConfigBox.Visible = false;
        CEnvir.Now += TimeSpan.FromMilliseconds(150); scene.AutoCombat.Tick();
        Check(scene.AutoCombat.State != AutoCombatState.Paused, "Closing modal must resume combat");
        scene.NPCID=900; scene.AutoCombat.Tick();
        Check(scene.AutoCombat.State==AutoCombatState.Paused,"Actual NPC interaction pauses even with hidden dialog");
        scene.NPCID=0; CEnvir.Now+=TimeSpan.FromMilliseconds(150); scene.AutoCombat.Tick();
        Check(scene.AutoCombat.State!=AutoCombatState.Paused,"Ended NPC interaction releases pause");
        user.NextActionTime = CEnvir.Now.AddSeconds(2);
        user.TryAttemptAction(new ObjectAction(MirAction.Moving, MirDirection.Right, new Point(65,64), 1, MagicType.None), null);
        Check(!scene.AutoCombat.Active, "Manual movement intent must stop even when action is busy");
        scene.AutoPotionBox.UpdateCombatTab();
        Check(Field<DXNumberBox>(scene.AutoPotionBox,"combatRadius").IsEnabled && scene.AutoPotionBox.AutoMightSkillCheckBox.IsEnabled,"Stopped settings must unlock");
        ReadyActions(scene); QueueClear(connection);
        var target = Mob(scene, 41, new Point(65,64));
        var decoy = Mob(scene, 42, new Point(64,66));
        scene.MouseObject = decoy; scene.TargetObject = decoy;
        Check(scene.AutoCombat.Start(config), "Restart combat"); ReadyActions(scene);
        connection.Process(new S.SafeZoneChanged { InSafeZone = true });
        Check(user.InSafeZone, "Server safe-zone notification updates the player state");
        for (int frame=0; frame<30 && !connection.SendList.OfType<C.Attack>().Any(); frame++)
        { CEnvir.Now += TimeSpan.FromMilliseconds(150); scene.AutoCombat.Tick(); }
        Check(scene.AutoCombat.Active && connection.SendList.OfType<C.Attack>().Count() == 1, "Adjacent warrior must keep hunting and send one attack in a safe zone: " + scene.AutoCombat.StatusText);
        Check(scene.AutoCombat.Target == target, "Mouse target must not replace selected combat target");
        CEnvir.Now += TimeSpan.FromMilliseconds(150); scene.AutoCombat.Tick();
        Check(connection.SendList.OfType<C.Attack>().Count() == 1, "Pending receipt must prevent duplicate attack");
        scene.ConfigBox.Visible = true; scene.AutoCombat.Tick();
        CEnvir.Now += TimeSpan.FromSeconds(6); scene.Automation.Tick(CEnvir.Now);
        Check(!scene.AutoCombat.Active && scene.AutoCombat.StopReason == AutoCombatStopReason.ActionTimeout, "Receipt must timeout while paused");
        connection.Process(new S.SafeZoneChanged { InSafeZone = false });
        scene.ConfigBox.Visible = false; QueueClear(connection); ReadyActions(scene);
        user.Class = MirClass.Wizard;
        target.CurrentLocation = new Point(70,64); decoy.Dead = true;
        Check(scene.AutoCombat.Start(AutoCombatSettings.Defaults(MirClass.Wizard)), "Wizard without learned attack starts with melee fallback");
        int fallbackMoves = 0;
        for (int frame=0; frame<80 && !connection.SendList.OfType<C.Attack>().Any(); frame++)
        {
            CEnvir.Now += TimeSpan.FromMilliseconds(150); ReadyActions(scene); scene.AutoCombat.Tick();
            foreach (var move in connection.SendList.OfType<C.Move>().ToArray())
            {
                fallbackMoves++;
                Check(!connection.SendList.OfType<C.Attack>().Any() && !connection.SendList.OfType<C.Magic>().Any(), "Wizard approaches without remote normal attacks or spells");
                QueueClear(connection);
                connection.Process(new S.ObjectMove { ObjectID=user.ObjectID, Location=user.CurrentLocation, Direction=move.Direction, Distance=move.Distance });
                Check(!scene.Automation.Pending, "Wizard fallback movement waits for the actual move receipt");
            }
        }
        var normalAttack = connection.SendList.OfType<C.Attack>().Single();
        Check(fallbackMoves>0 && Client.Navigation.NavigationGrid.Distance(user.CurrentLocation,target.CurrentLocation)==1, "Wizard without spells approaches to adjacent melee range");
        Check(normalAttack.AttackMagic==MagicType.None && !connection.SendList.OfType<C.Magic>().Any(), "Wizard fallback sends an ordinary attack packet without magic");
        connection.Process(new S.ObjectAttack { ObjectID=user.ObjectID, Location=user.CurrentLocation, Direction=normalAttack.Direction, AttackMagic=normalAttack.AttackMagic });
        Check(!scene.Automation.Pending && scene.AutoCombat.Active, "Wizard normal attack receipt keeps hunting active");
        scene.AutoCombat.Stop(); QueueClear(connection); ReadyActions(scene);
        user.CurrentLocation = new Point(64,64); target.CurrentLocation = new Point(65,64); decoy.Dead = false;
        scene.AutoPotionBox.UpdateCombatTab();
        var thunder = Learn(scene, MagicType.ThunderBolt);
        scene.AutoPotionBox.UpdateCombatTab();
        Check((MagicType)Field<DXComboBox>(scene.AutoPotionBox,"combatPrimary").SelectedItem==MagicType.ThunderBolt,"Newly learned attack refreshes dropdown without relogin");
        var spellConfig = AutoCombatSettings.Defaults(MirClass.Wizard); spellConfig.MagicShield = spellConfig.Renounce = false;
        Check(scene.AutoCombat.Start(spellConfig), "Wizard start"); ReadyActions(scene);
        scene.MouseObject = decoy; scene.TargetObject = decoy;
        var context = scene.Automation.Coordinator.Context(target.ObjectID, MagicType.ThunderBolt);
        Check(scene.CombatActions.Cast(MagicType.ThunderBolt, target, context) == ActionSubmission.Sent, "Learned ranged spell must send");
        var cast = connection.SendList.OfType<C.Magic>().Single();
        Check(cast.Target == target.ObjectID && cast.Location == target.CurrentLocation, "Spell must carry explicit combat ID and location");
        Check(!connection.SendList.OfType<C.Attack>().Any(), "Wizard cast must not fall back to melee");
        connection.Process(new S.ObjectMagic { ObjectID=user.ObjectID, Type=MagicType.ThunderBolt, CurrentLocation=user.CurrentLocation,
            Direction=user.Direction, Targets=new List<uint>{target.ObjectID}, Locations=new List<Point>{target.CurrentLocation}, Cast=true });
        Check(!scene.Automation.Pending, "Actual ObjectMagic handler must settle spell receipt");
        ReadyActions(scene); thunder.NextCast=CEnvir.Now.AddSeconds(3);
        Check(scene.CombatActions.Cast(MagicType.ThunderBolt,target,context)==ActionSubmission.Rejected && scene.CombatActions.LastRejection==CombatRejection.Cooldown,"Server-derived cooldown must reject early cast");
        thunder.NextCast=DateTime.MinValue; ReadyActions(scene);
        Check(scene.CombatActions.Cast(MagicType.ThunderBolt,target,context)==ActionSubmission.Sent,"Retry cast submitted for rejection feedback");
        connection.Process(new S.ObjectMagic { ObjectID=user.ObjectID, Type=MagicType.ThunderBolt, CurrentLocation=user.CurrentLocation, Direction=user.Direction, Targets=new List<uint>{target.ObjectID}, Locations=new List<Point>{target.CurrentLocation}, Cast=false });
        Check(scene.AutoCombat.StatusText!="技能未能执行，稍后重试","Rejected spell cannot mutate combat status inside network callback");
        scene.Automation.ProcessFeedback();
        Check(scene.AutoCombat.StatusText=="技能未能执行，稍后重试" && scene.AutoCombat.Active,"Unknown server rejection is retried without inventing resource failure");
        thunder.NextCast=DateTime.MinValue; ReadyActions(scene); user.CurrentMP=0;
        Check(scene.CombatActions.CheckMagic(thunder)==CombatRejection.Mana,"MP shortage must be classified");
        user.CurrentMP=240; user.Poison=PoisonType.Silenced;
        Check(scene.CombatActions.CheckMagic(thunder)==CombatRejection.Controlled,"Silence must not be classified as resource shortage");
        user.Poison=PoisonType.None;
        Check(scene.CombatActions.Cast(MagicType.ThunderBolt,null,context)==ActionSubmission.Rejected && scene.CombatActions.LastRejection==CombatRejection.InvalidTarget,"Missing target has explicit rejection");
        var far=Mob(scene,43,new Point(80,64));
        Check(scene.CombatActions.Cast(MagicType.ThunderBolt,far,context)==ActionSubmission.Rejected && scene.CombatActions.LastRejection==CombatRejection.OutOfRange,"Distant cast has explicit rejection");
        far.Dead=true; user.Dead=true;
        Check(scene.CombatActions.CheckSpellState()==CombatRejection.InvalidState,"Shared manual and automatic spell guard rejects death");
        user.Dead=false; user.NextMagicTime=CEnvir.Now.AddSeconds(1);
        Check(scene.CombatActions.CheckSpellState()==CombatRejection.Cooldown,"Shared spell guard respects global magic clock");
        ReadyActions(scene); scene.Automation.Coordinator.Release(ActionOrigin.Combat);
        Check(scene.CombatActions.Cast(MagicType.ThunderBolt,target,context)==ActionSubmission.Rejected && scene.CombatActions.LastRejection==CombatRejection.InvalidContext,"Retired intent has explicit rejection");
        scene.AutoCombat.Stop();
        var decisionClock=CEnvir.Now;
        using(var timed=new AutoCombatController(scene,()=>decisionClock))
        {
            target.Dead=decoy.Dead=true; ReadyActions(scene); QueueClear(connection); user.Class=MirClass.Warrior;
            Check(timed.Start(config),"Controller accepts injected decision clock"); timed.Tick();
            CEnvir.Now+=TimeSpan.FromSeconds(2); timed.Tick();
            Check(timed.State==AutoCombatState.Searching,"Global clock cannot advance injected empty confirmation");
            decisionClock+=TimeSpan.FromMilliseconds(1100); timed.Tick();
            Check(timed.State==AutoCombatState.Waiting,"Injected decision clock advances empty confirmation");
            typeof(AutoCombatController).GetField("blockedSince",Instance).SetValue(timed,decisionClock);
            var retry=typeof(AutoCombatController).GetMethod("Retry",Instance);
            decisionClock+=TimeSpan.FromMilliseconds(2999); retry.Invoke(timed,new object[]{true});
            Check(timed.Active,"Return obstruction allows recovery before three seconds");
            decisionClock+=TimeSpan.FromMilliseconds(1); retry.Invoke(timed,new object[]{true});
            Check(!timed.Active && timed.StopReason==AutoCombatStopReason.ReturnBlocked,"Three-second obstruction stops return before replan limit");
            target.Dead=decoy.Dead=false;
        }
        user.Class=MirClass.Wizard;
        user.Class=MirClass.Taoist; var talisman=Learn(scene,MagicType.ExplosiveTalisman);
        Check(scene.CombatActions.CheckMagic(talisman,true)==CombatRejection.Material,"Taoist must require equipped amulet");
        var amuletInfo=Globals.ItemInfoList.CreateNewObject(); amuletInfo.ItemType=ItemType.Amulet; amuletInfo.Shape=0;
        var amulet=new ClientUserItem { Info=amuletInfo, Count=2 }; scene.Equipment[(int)EquipmentSlot.Amulet]=amulet;
        Check(scene.CombatActions.CheckMagic(talisman,true)==CombatRejection.None && amulet.Count==2,"Material check must not deduct local count");
        user.Class=MirClass.Assassin; foreach(var flower in AutoCombatSkillPolicy.Flowers) Learn(scene,flower);
        var assassin=AutoCombatSettings.Defaults(MirClass.Assassin); assassin.FourFlowers=true;
        scene.AutoSkills.Reset(); Check(scene.AutoSkills.Melee(assassin)==MagicType.FullBloom,"First flower policy");
        scene.Automation.Coordinator.Claim(ActionOrigin.Combat); ReadyActions(scene); QueueClear(connection);
        var first=scene.AutoSkills.Melee(assassin); context=scene.Automation.Coordinator.Context(target.ObjectID,first);
        Check(scene.CombatActions.Prepare(first,context)==ActionSubmission.PreparedLocal,"Flower selection alone is local preparation");
        Check(scene.AutoSkills.Melee(assassin)==first,"Local preparation cannot advance flower");
        Check(scene.CombatActions.Attack(target,first,context)==ActionSubmission.Sent,"Flower attack must send");
        connection.Process(new S.MagicToggle { Magic=first, CanUse=false });
        Check(scene.AutoSkills.Melee(assassin)==first,"Consumption alone cannot advance flower");
        connection.Process(new S.ObjectAttack { ObjectID=user.ObjectID, AttackMagic=first, Location=user.CurrentLocation, Direction=user.Direction });
        Check(scene.AutoSkills.Melee(assassin)==first,"Network callbacks must not advance flower before scene processing");
        scene.Automation.ProcessFeedback();
        Check(scene.AutoSkills.Melee(assassin)==AutoCombatSkillPolicy.NextFlower(first),"Matched attack plus consumption must advance flower");
        scene.Automation.Coordinator.Release(ActionOrigin.Combat); ReadyActions(scene); QueueClear(connection);
        var fullBloom=user.Magics.First(x=>x.Key.Magic==MagicType.FullBloom); user.Magics.Remove(fullBloom.Key);
        scene.AutoSkills.Reset(); Check(scene.AutoSkills.Melee(assassin)==MagicType.WhiteLotus,"Opening flower may use learned WhiteLotus when FullBloom is unavailable");
        user.Magics[fullBloom.Key]=fullBloom.Value; scene.AutoSkills.Reset();
        user.Class=MirClass.Warrior; scene.TargetObject=scene.MagicObject=scene.MouseObject=null;
        scene.AutoPotionBox.UpdateCombatTab();
        var tab=Field<DXTab>(scene.AutoPotionBox,"AutoBattleTab");
        Field<DXTabControl>(scene.AutoPotionBox,"SupportTabControl").SelectedTab=tab;
        foreach(var size in new[]{new Size(1024,768),new Size(1440,900),new Size(1280,800),new Size(1366,768),new Size(1600,900),new Size(1920,1080)})
        {
            Reset(size); scene.Size=size; scene.AutoPotionBox.Location=new Point(20,20); scene.AutoPotionBox.Visible=true; scene.AutoPotionBox.UpdateCombatTab();
            Check(new Rectangle(Point.Empty,size).Contains(new Rectangle(scene.AutoCombatButton.Location,scene.AutoCombatButton.Size)),"Floating shortcut remains in viewport at "+size);
            Check(scene.AutoPotionBox.DisplayArea.Right<=size.Width && scene.AutoPotionBox.DisplayArea.Bottom<=size.Height,"Combat window must fit at "+size);
            foreach(var control in ((List<DXControl>)typeof(DXControl).GetProperty("Controls",Instance).GetValue(tab)).Where(x=>x.IsVisible))
                Check(new Rectangle(Point.Empty,tab.Size).Contains(new Rectangle(control.Location,control.Size)),"Combat control outside tab at "+size+": "+control.GetType().Name);
            Render(scene,Path.Combine(evidence,"combat-"+size.Width+"x"+size.Height+".png"));
        }
        scene.AutoPotionBox.Visible=false; QueueClear(connection); ReadyActions(scene);
        Learn(scene,MagicType.BladeStorm); user.CanBladeStorm=false;
        scene.Automation.Coordinator.Claim(ActionOrigin.Combat); context=scene.Automation.Coordinator.Context(0,MagicType.BladeStorm);
        Check(scene.CombatActions.Prepare(MagicType.BladeStorm,context)==ActionSubmission.Sent,"BladeStorm preparation must send real toggle: check="+scene.CombatActions.CheckMagic(scene.CombatActions.Learned(MagicType.BladeStorm))+", busy="+scene.CombatActions.Busy+", pending="+scene.Automation.Pending+", owner="+scene.Automation.Coordinator.Owner);
        Check(scene.CombatActions.Attack(target,MagicType.None,context)==ActionSubmission.Busy,"Preparation and attack share one pending ledger");
        connection.Process(new S.MagicToggle{Magic=MagicType.BladeStorm,CanUse=true});
        Check(!scene.Automation.Pending && user.CanBladeStorm,"Toggle reply settles preparation and preserves normal readiness");
        scene.Automation.Coordinator.Release(ActionOrigin.Combat); ReadyActions(scene); QueueClear(connection);
        var auxiliary=config.Snapshot(); auxiliary.BladeStorm=auxiliary.FlamingSword=true;
        Learn(scene,MagicType.FlamingSword); user.CanBladeStorm=user.CanFlamingSword=false; scene.AutoSkills.Reset();
        scene.Automation.Coordinator.Claim(ActionOrigin.Combat);
        Check(scene.AutoSkills.Tick(auxiliary,true),"First auxiliary preparation submits");
        connection.Process(new S.MagicToggle{Magic=MagicType.BladeStorm,CanUse=false});
        CEnvir.Now+=TimeSpan.FromMilliseconds(150); ReadyActions(scene);
        Check(scene.AutoSkills.Tick(auxiliary,true) && connection.SendList.OfType<C.MagicToggle>().Last().Magic==MagicType.FlamingSword,"Independent auxiliary backoff allows other preparation after rejection");
        connection.Process(new S.MagicToggle{Magic=MagicType.FlamingSword,CanUse=true});
        scene.Automation.Coordinator.Release(ActionOrigin.Combat); ReadyActions(scene); QueueClear(connection);
        AutoLoop(scene,connection,config,target,decoy);
        AutoLootRun(scene,connection,config,target,decoy);
        Check(scene.AutoCombat.Start(config),"Start for escape test");
        var escape=new KeyEventArgs(Keys.Escape); scene.OnKeyDown(escape);
        Check(escape.Handled && !scene.AutoCombat.Active,"Esc must stop combat before ordinary window closing");
        Check(scene.AutoCombat.Start(config),"Start for low health test"); user.CurrentHP=200; scene.AutoCombat.Tick();
        Check(!scene.AutoCombat.Active && scene.AutoCombat.StopReason==AutoCombatStopReason.LowHealth,"HP threshold must stop and require manual restart");
        user.CurrentHP=650; Check(scene.AutoCombat.Start(config),"Start for map epoch test");
        scene.Automation.MapChanged(); scene.AutoCombat.Tick();
        Check(!scene.AutoCombat.Active && scene.AutoCombat.StopReason==AutoCombatStopReason.MapChanged,"Map change must stop combat");
        Check(scene.AutoCombat.Start(config),"Start for disconnect test"); connection.Connected=false; scene.AutoCombat.Tick();
        Check(!scene.AutoCombat.Active && !CEnvir.TryEnqueue(new C.Attack()),"Disconnected queue must reject actual submission");
    }
    private static void AutoLootRun(GameScene scene, CConnection connection, AutoCombatSettings config, MonsterObject first, MonsterObject second)
    {
        var user=scene.User; first.Dead=second.Dead=true; user.CurrentLocation=new Point(64,64);
        user.NextRunTime=DateTime.MinValue; user.BagWeight=user.WearWeight=0; user.Stats[Stat.PickUpRadius]=0;
        ReadyActions(scene); QueueClear(connection);
        scene.Automation.Coordinator.Claim(ActionOrigin.Combat);
        var context=scene.Automation.Coordinator.Context();
        var blocker=Mob(scene,200,new Point(65,64));
        Check(scene.CombatActions.Move(new Point(66,64),context)==ActionSubmission.Rejected && connection.SendList.IsEmpty,"Run rejects an occupied intermediate tile");
        blocker.CurrentLocation=new Point(66,64);
        Check(scene.CombatActions.Move(new Point(66,64),context)==ActionSubmission.Rejected && connection.SendList.IsEmpty,"Run rejects an occupied destination");
        blocker.Dead=true;
        user.NextRunTime=CEnvir.Now.AddSeconds(5);
        Check(scene.CombatActions.Move(new Point(66,64),context)==ActionSubmission.Rejected,"Run cooldown rejects a two-tile submission");
        user.NextRunTime=DateTime.MinValue;user.BagWeight=user.Stats[Stat.BagWeight]+1;
        Check(scene.CombatActions.Move(new Point(66,64),context)==ActionSubmission.Rejected,"Excess bag weight prevents running");
        user.BagWeight=0;user.WearWeight=user.Stats[Stat.WearWeight]+1;
        Check(scene.CombatActions.Move(new Point(66,64),context)==ActionSubmission.Rejected,"Excess equipment weight prevents running");
        user.WearWeight=0;
        Check(scene.CombatActions.Move(new Point(66,65),context)==ActionSubmission.Rejected,"Run rejects a non-straight endpoint");
        scene.Automation.Coordinator.Release(ActionOrigin.Combat);
        var info=Globals.ItemInfoList.CreateNewObject();info.ItemName="自动拾取测试";info.ItemType=ItemType.Consumable;
        connection.Process(new S.ObjectItem {ObjectID=201,Location=new Point(68,64),Item=new ClientUserItem{Info=info,Count=1,AddedStats=new Stats()}});
        Check(scene.AutoCombat.Start(config),"Start automatic pickup");
        int moves=0,pickups=0;bool running=false;var inventory=scene.Inventory.ToArray();
        for(int frame=0;frame<40 && pickups==0;frame++)
        {
            CEnvir.Now+=TimeSpan.FromMilliseconds(150);ReadyActions(scene);scene.AutoCombat.Tick();
            Library.Network.Packet packet;
            while(connection.SendList.TryDequeue(out packet))
            {
                var move=packet as C.Move;
                if(move!=null)
                {
                    moves++;running|=move.Distance==2;
                    ReadyActions(scene);
                    Check(scene.CombatActions.PickUp(scene.Automation.Coordinator.Context(201))==ActionSubmission.Busy,"Pickup waits while running receipt is pending");
                    connection.Process(new S.ObjectMove{ObjectID=user.ObjectID,Location=user.CurrentLocation,Direction=move.Direction,Distance=move.Distance});
                    Check(!scene.Automation.Pending,"Real move reply settles loot movement");
                }
                if(packet is C.PickUp)pickups++;
            }
        }
        Check(moves>0 && running && pickups==1 && user.CurrentLocation==new Point(68,64),"Loot chase sends actual running and pickup packets");
        Check(scene.MapControl.Objects.Any(x=>x.ObjectID==201) && scene.Inventory.SequenceEqual(inventory),"Pickup request never removes floor item or credits inventory locally");
        CEnvir.Now+=TimeSpan.FromMilliseconds(100);ReadyActions(scene);scene.AutoCombat.Tick();
        Check(connection.SendList.IsEmpty && !scene.Automation.Pending,"Pickup uses bounded response wait without a nonexistent action receipt");
        connection.Process(new S.ObjectRemove{ObjectID=201});
        first.Dead=false;first.CurrentLocation=new Point(69,64);
        for(int frame=0;frame<20 && !connection.SendList.OfType<C.Attack>().Any();frame++)
        { CEnvir.Now+=TimeSpan.FromMilliseconds(150);ReadyActions(scene);scene.AutoCombat.Tick(); }
        Check(connection.SendList.OfType<C.Attack>().Count()==1 && scene.AutoCombat.Target==first,"Actual object-removal reply resumes hunting");
        var attack=connection.SendList.OfType<C.Attack>().Single();
        connection.Process(new S.ObjectAttack{ObjectID=user.ObjectID,Location=user.CurrentLocation,Direction=attack.Direction,AttackMagic=attack.AttackMagic});
        first.Dead=true;scene.AutoCombat.Stop();ReadyActions(scene);QueueClear(connection);
        user.CurrentLocation=new Point(64,64);user.Stats[Stat.PickUpRadius]=2;scene.PickUpTime=DateTime.MinValue;
        connection.Process(new S.ObjectItem{ObjectID=202,Location=new Point(66,64),Item=new ClientUserItem{Info=info,Count=1,AddedStats=new Stats()}});
        Check(scene.AutoCombat.Start(config),"Start pickup with radius bonus");
        scene.ConfigBox.Visible=true;CEnvir.Now+=TimeSpan.FromMilliseconds(150);scene.AutoCombat.Tick();
        Check(connection.SendList.IsEmpty,"Modal settings pause automatic pickup");
        scene.ConfigBox.Visible=false;CEnvir.Now+=TimeSpan.FromMilliseconds(150);ReadyActions(scene);scene.AutoCombat.Tick();
        Check(connection.SendList.OfType<C.PickUp>().Count()==1 && !connection.SendList.OfType<C.Move>().Any(),"Pickup radius bonus avoids movement");
        QueueClear(connection);CEnvir.Now+=TimeSpan.FromMilliseconds(750);scene.AutoCombat.Tick();
        Check(connection.SendList.OfType<C.PickUp>().Count()==1,"Unconfirmed pickup has one delayed retry");
        QueueClear(connection);CEnvir.Now+=TimeSpan.FromMilliseconds(750);scene.AutoCombat.Tick();
        Check(connection.SendList.IsEmpty && scene.AutoCombat.Active,"Failed pickup backs off and keeps hunting active");
        scene.AutoCombat.Stop();connection.Process(new S.ObjectRemove{ObjectID=202});user.Stats[Stat.PickUpRadius]=0;
        var toggle=Field<DXCheckBox>(scene.AutoPotionBox,"combatPickUp");scene.AutoPotionBox.UpdateCombatTab();
        Check(toggle.IsEnabled,"Pickup setting editable while stopped");toggle.Checked=false;
        var withoutLoot=scene.AutoPotionBox.ReadCombatSettings();Check(!withoutLoot.AutoPickUp,"Settings checkbox controls pickup");
        Check(scene.AutoCombat.Start(withoutLoot),"Start with pickup disabled");scene.AutoPotionBox.UpdateCombatTab();
        Check(!toggle.IsEnabled,"Pickup setting locked while running");
        connection.Process(new S.ObjectItem{ObjectID=203,Location=user.CurrentLocation,Item=new ClientUserItem{Info=info,Count=1,AddedStats=new Stats()}});
        CEnvir.Now+=TimeSpan.FromMilliseconds(150);ReadyActions(scene);scene.AutoCombat.Tick();
        Check(!connection.SendList.OfType<C.PickUp>().Any(),"Disabled pickup never sends a pickup packet");
        scene.AutoCombat.Stop();connection.Process(new S.ObjectRemove{ObjectID=203});toggle.Checked=true;scene.AutoPotionBox.UpdateCombatTab();
        ReadyActions(scene);QueueClear(connection);
    }
    private static void AutoLoop(GameScene scene, CConnection connection, AutoCombatSettings config, MonsterObject first, MonsterObject second)
    {
        var user=scene.User; user.CurrentLocation=new Point(64,64); first.Dead=second.Dead=false;
        first.CurrentLocation=new Point(68,64); second.CurrentLocation=new Point(64,69);
        ReadyActions(scene); QueueClear(connection); Check(scene.AutoCombat.Start(config),"Start continuous hunt");
        var killed=new HashSet<uint>(); int moves=0, runs=0, returnRuns=0;
        for(int frame=0; frame<200 && (killed.Count<2 || scene.AutoCombat.State!=AutoCombatState.Waiting); frame++)
        {
            CEnvir.Now+=TimeSpan.FromMilliseconds(150); ReadyActions(scene); scene.AutoCombat.Tick();
            Library.Network.Packet packet;
            while(connection.SendList.TryDequeue(out packet))
            {
                var move=packet as C.Move;
                if(move!=null)
                {
                    if(move.Distance==2){runs++;if(scene.AutoCombat.State==AutoCombatState.Returning)returnRuns++;}
                    moves++; Check(Client.Navigation.NavigationGrid.Distance(user.CurrentLocation,scene.AutoCombat.Center)<=config.Radius,"Hunt/return movement stays inside fixed radius");
                    connection.Process(new S.ObjectMove { ObjectID=user.ObjectID, Location=user.CurrentLocation, Direction=move.Direction, Distance=move.Distance });
                    Check(!scene.Automation.Pending,"Actual move handler settles combat movement ledger");
                }
                var attack=packet as C.Attack;
                if(attack!=null)
                {
                    var victim=scene.AutoCombat.Target; Check(victim!=null && !victim.Dead,"Each attack has a live eligible combat target");
                    connection.Process(new S.ObjectAttack { ObjectID=user.ObjectID,Location=user.CurrentLocation,Direction=attack.Direction,AttackMagic=attack.AttackMagic });
                    Check(!scene.Automation.Pending,"Actual attack handler settles hunt receipt");
                    victim.Dead=true; killed.Add(victim.ObjectID); scene.AutoCombat.ObjectsChanged();
                }
            }
        }
        Check(runs>0 && returnRuns>0,"Actual hunt and return packets use two-tile running");
        Check(killed.Count==2 && moves>0,"Controller approaches and changes between multiple targets without mouse input");
        Check(scene.AutoCombat.State==AutoCombatState.Waiting && user.CurrentLocation==scene.AutoCombat.Center,"Confirmed empty hunt returns to center then waits");
        scene.AutoCombat.Stop(); ReadyActions(scene); QueueClear(connection);
        user.Class=MirClass.Wizard; user.CurrentMP=240;
        var thunder=scene.CombatActions.Learned(MagicType.ThunderBolt); thunder.NextCast=CEnvir.Now.AddSeconds(5);
        Learn(scene,MagicType.FireBall); first.Dead=false; first.CurrentLocation=new Point(user.CurrentLocation.X+6,user.CurrentLocation.Y);
        var spells=AutoCombatSettings.Defaults(MirClass.Wizard); Check(scene.AutoCombat.Start(spells),"Start ranged controller");
        for(int frame=0;frame<30 && !connection.SendList.OfType<C.Magic>().Any();frame++)
        { CEnvir.Now+=TimeSpan.FromMilliseconds(150); ReadyActions(scene); scene.AutoCombat.Tick(); }
        var cast=connection.SendList.OfType<C.Magic>().Single();
        Check(cast.Type==MagicType.FireBall && cast.Target==first.ObjectID && !connection.SendList.OfType<C.Move>().Any(),"Controller uses backup during primary cooldown at current legal casting position");
        connection.Process(new S.ObjectMagic { ObjectID=user.ObjectID,Type=cast.Type,CurrentLocation=user.CurrentLocation,Direction=cast.Direction,Targets=new List<uint>{first.ObjectID},Locations=new List<Point>{first.CurrentLocation},Cast=true });
        QueueClear(connection); ReadyActions(scene); thunder.NextCast=DateTime.MinValue; user.CurrentMP=0;
        CEnvir.Now+=TimeSpan.FromMilliseconds(150); scene.AutoCombat.Tick();
        Check(scene.AutoCombat.State==AutoCombatState.ResourceWait,"All learned ranged attacks lacking mana enter resource wait");
        scene.ConfigBox.Visible=true; scene.AutoCombat.Tick(); CEnvir.Now+=TimeSpan.FromSeconds(20); scene.AutoCombat.Tick();
        Check(scene.AutoCombat.Active && scene.AutoCombat.State==AutoCombatState.Paused,"Paused resource wait cannot expire in background");
        scene.ConfigBox.Visible=false; CEnvir.Now+=TimeSpan.FromMilliseconds(150); scene.AutoCombat.Tick();
        Check(scene.AutoCombat.State==AutoCombatState.ResourceWait,"Resume revalidates target and keeps frozen resource wait");
        CEnvir.Now+=TimeSpan.FromMilliseconds(9900); scene.AutoCombat.Tick(); Check(scene.AutoCombat.Active,"Resource wait allows recovery before ten seconds");
        user.CurrentMP=240; ReadyActions(scene); CEnvir.Now+=TimeSpan.FromMilliseconds(150); scene.AutoCombat.Tick();
        Check(scene.AutoCombat.State==AutoCombatState.Fighting && connection.SendList.OfType<C.Magic>().Any(),"Mana recovery resumes actual casting");
        var resumed=connection.SendList.OfType<C.Magic>().Last();
        connection.Process(new S.ObjectMagic { ObjectID=user.ObjectID,Type=resumed.Type,CurrentLocation=user.CurrentLocation,Direction=resumed.Direction,Targets=new List<uint>{first.ObjectID},Locations=new List<Point>{first.CurrentLocation},Cast=true });
        ReadyActions(scene); QueueClear(connection); user.CurrentMP=0; CEnvir.Now+=TimeSpan.FromMilliseconds(150); scene.AutoCombat.Tick();
        CEnvir.Now+=TimeSpan.FromSeconds(10); scene.AutoCombat.Tick();
        Check(!scene.AutoCombat.Active && scene.AutoCombat.StopReason==AutoCombatStopReason.Resources,"Ten seconds of confirmed resource shortage stops ranged hunting");
        user.Class=MirClass.Warrior; user.CurrentMP=240; ReadyActions(scene); QueueClear(connection);
    }
    internal static int RunAutoCombat(string[] args)
    {
        try
        {
            string data=args[0], evidence=args[1]; Directory.CreateDirectory(evidence);
            Config.FullScreen=false; Config.GameSize=new Size(1024,768); Config.LogChat=false;
            Config.SystemVolume=Config.MusicVolume=Config.PlayerVolume=Config.MonsterVolume=Config.MagicVolume=0;
            CEnvir.Now=DateTime.UtcNow; Directory.CreateDirectory("Data"); InitializeDatabase();
            var map=BlankMap(Path.GetFullPath("Map")); LoadLibraries(data,evidence);
            using(var form=new TargetForm { ClientSize=Config.GameSize })
            {
                CEnvir.Target=form; DXManager.Create();
                try
                {
                    string installed=Path.Combine(Environment.CurrentDirectory,GameUiOfficialV1Catalog.PackageRelativePath);
                    bool official=args.Length>2;
                    if(official) { Directory.CreateDirectory(Path.GetDirectoryName(installed)); File.Copy(args[2],installed); }
                    foreach(var style in official ? new[]{"Legacy","OfficialV1"} : new[]{"Legacy"})
                    using(var owner=style=="Legacy" ? GameUiStartupSession.Prepare("Legacy",Environment.CurrentDirectory) : GameUiStartupSession.PrepareForLaunch("Legacy",Environment.CurrentDirectory,new[]{"--game-ui-preview"}))
                    {
                        Publish(owner); Check(owner.EffectiveStyle.ToString()==style,"Combat scene UI preflight: "+owner.Diagnostic);
                        string screenshots=Path.Combine(evidence,style); Directory.CreateDirectory(screenshots);
                        Reset(new Size(1024,768));
                        using(var scene=new GameScene(Config.GameSize))
                        {
                            Populate(scene,map);
                            using(var socket=new TcpClient())
                            {
                                // No connect, receive pump or network processing: inspect only the actual outgoing queue.
                                CEnvir.Connection=new CConnection(socket); AutoScene(scene,CEnvir.Connection,form,screenshots); CEnvir.Connection=null;
                            }
                        }
                        Publish(null);
                    }
                }
                finally { CEnvir.Connection=null; Publish(null); DXManager.Unload(); }
            }
            File.WriteAllText(Path.Combine(evidence,"auto-combat-scene-result.txt"),"PASS "+checks+" checks; real Client constructors, no server connection");
            Console.WriteLine("AutoCombat scene PASS: "+checks+" checks"); return 0;
        }
        catch(Exception e)
        {
            Console.Error.WriteLine(e);
            if(Directory.Exists("Errors")) foreach(var log in Directory.GetFiles("Errors","*.txt")) Console.Error.WriteLine(File.ReadAllText(log));
            return 1;
        }
    }
}
