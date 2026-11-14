using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Client.Envir;
using Client.Models.Automation;
using Client.Navigation;
using Client.Scenes;
using Library;

namespace Client.Models.Combat
{
    /// <summary>Online fixed-area hunting. All sends pass through the shared executor and normal client clocks.</summary>
    public sealed class AutoCombatController : IDisposable
    {
        private readonly GameScene scene;
        private readonly Func<DateTime> clock;
        private DateTime Now => clock();
        private readonly AutoCombatTargetSelector selector = new AutoCombatTargetSelector();
        private AutoCombatSettings settings;
        private long epoch;
        private DateTime nextDecision, nextScan, emptySince, resourceSince, blockedSince, pausedAt;
        private IReadOnlyList<Point> route = new Point[0];
        private Point plannedTarget;
        private uint targetId;
        private int replans;
        private NavigationSearch returnSearch, lootSearch;
        private uint lootId;
        private int pickUpAttempts;
        private DateTime nextPickUp;
        private readonly Dictionary<uint, DateTime> skippedLoot = new Dictionary<uint, DateTime>();
        public bool Active => State != AutoCombatState.Stopped;
        public AutoCombatState State { get; private set; }
        public AutoCombatStopReason StopReason { get; private set; }
        public TargetSearchResult SearchResult { get; private set; }
        public string StatusText { get; private set; } = "尚未开始";
        public Point Center { get; private set; }
        public MonsterObject Target => targetId == 0 ? null : scene.MapControl.Objects.OfType<MonsterObject>().FirstOrDefault(x => x.ObjectID == targetId);
        private bool HasLearnedAttack => AutoCombatSkillPolicy.Attacks(settings).Any(x => scene.CombatActions.Learned(x) != null);
        private bool UsesRangedAttack => AutoCombatSkillPolicy.Ranged(scene.User.Class) &&
            (scene.User.Class != MirClass.Wizard || HasLearnedAttack);
        public event Action Changed;
        public AutoCombatController(GameScene scene, Func<DateTime> clock = null)
        { this.scene = scene; this.clock = clock ?? (() => CEnvir.Now); scene.Automation.Feedback += Feedback; scene.Automation.MapInvalidated += OnMapChanged; }
        private void OnMapChanged()
        { if (Active) Stop(AutoCombatStopReason.MapChanged, "切换地图，挂机已停止"); }
        public bool Start(AutoCombatSettings configuration)
        {
            Stop(AutoCombatStopReason.Manual, "尚未开始");
            settings = configuration.Snapshot(); settings.Normalize(scene.User?.Class ?? settings.Class);
            var reason = EnvironmentReason();
            if (reason != AutoCombatStopReason.None) { Stop(reason, ReasonText(reason)); return false; }
            if (UsesRangedAttack && !HasLearnedAttack)
            { Stop(AutoCombatStopReason.Resources, "没有已学会的合法攻击技能，请调整主备用技能"); return false; }
            scene.Navigation.Cancel();
            scene.Automation.Coordinator.Claim(ActionOrigin.Combat);
            epoch = scene.Automation.Coordinator.MapEpoch;
            Center = scene.User.CurrentLocation;
            scene.AutoRun = scene.CanRun = false;
            scene.MapControl.MapButtons = System.Windows.Forms.MouseButtons.None;
            scene.MapControl.Mining = false;
            scene.User.MagicAction = null;
            scene.TargetObject = scene.MagicObject = null;
            scene.AutoSkills.Reset(); selector.Reset();
            nextDecision = nextScan = emptySince = resourceSince = blockedSince = DateTime.MinValue;
            StopReason = AutoCombatStopReason.None;
            Set(AutoCombatState.Searching, "正在寻找附近怪物");
            return true;
        }
        public void Stop(AutoCombatStopReason reason = AutoCombatStopReason.Manual, string message = "挂机已停止")
        {
            targetId = 0; ClearLoot(); skippedLoot.Clear(); route = new Point[0]; returnSearch = null; selector.Reset();
            emptySince = resourceSince = blockedSince = pausedAt = DateTime.MinValue; replans = 0;
            StopReason = reason;
            scene.Automation.Coordinator.Release(ActionOrigin.Combat);
            Set(AutoCombatState.Stopped, message);
        }
        private AutoCombatStopReason EnvironmentReason()
        {
            var user = scene.User;
            if (CEnvir.Connection == null || !CEnvir.Connection.Connected || CEnvir.Connection.Disconnecting) return AutoCombatStopReason.Disconnected;
            if (user == null || scene.Observer || scene.MapControl?.Cells == null || scene.MapControl.MapInfo == null || CEnvir.GameUiOperationsBlocked)
                return AutoCombatStopReason.InvalidEnvironment;
            if (user.Dead) return AutoCombatStopReason.Dead;
            if (user.InSafeZone) return AutoCombatStopReason.SafeZone;
            if (user.Horse != HorseType.None) return AutoCombatStopReason.Mounted;
            if (user.AttackMode != AttackMode.Peace) return AutoCombatStopReason.AttackMode;
            if (user.Stats[Stat.Health] <= 0 || (long)user.CurrentHP * 100 <= (long)user.Stats[Stat.Health] * settings.StopHealthPercent)
                return AutoCombatStopReason.LowHealth;
            return AutoCombatStopReason.None;
        }
        private bool PauseRequired => !scene.IsEnabled || (CEnvir.Target != null ? !CEnvir.Target.ContainsFocus : System.Windows.Forms.Form.ActiveForm == null) ||
            scene.NPCID != 0 || scene.Controls.Any(x => x.IsVisible && x.Modal) || scene.ConfigBox.IsVisible || scene.ConfigBox.KeyBindWindow.IsVisible;
        private static string ReasonText(AutoCombatStopReason reason)
        {
            switch (reason)
            {
                case AutoCombatStopReason.LowHealth: return "血量过低，挂机已停止";
                case AutoCombatStopReason.Dead: return "角色死亡，挂机已停止";
                case AutoCombatStopReason.SafeZone: return "安全区内不能挂机";
                case AutoCombatStopReason.Mounted: return "请下马后开始挂机";
                case AutoCombatStopReason.AttackMode: return "请切换和平模式后开始挂机";
                case AutoCombatStopReason.Disconnected: return "连接已断开，挂机已停止";
                default: return "当前环境不能挂机";
            }
        }
        private IEnumerable<CombatTargetSnapshot> Snapshot()
        {
            int map = scene.MapControl.MapInfo.Index;
            foreach (var mob in scene.MapControl.Objects.OfType<MonsterObject>())
                yield return new CombatTargetSnapshot { Id = mob.ObjectID, Location = mob.CurrentLocation, MapIndex = map,
                    Visible = mob.Visible, Dead = mob.Dead, Pet = !string.IsNullOrEmpty(mob.PetOwner), Companion = mob.CompanionObject != null,
                    Boss = mob.MonsterInfo?.IsBoss == true, AI = mob.MonsterInfo?.AI ?? -1 };
        }
        private bool Eligible(MonsterObject mob) => mob != null && AutoCombatTargetSelector.Eligible(new CombatTargetSnapshot {
            Id = mob.ObjectID, Location = mob.CurrentLocation, MapIndex = scene.MapControl.MapInfo.Index, Visible = mob.Visible,
            Dead = mob.Dead, Pet = !string.IsNullOrEmpty(mob.PetOwner), Companion = mob.CompanionObject != null,
            Boss = mob.MonsterInfo?.IsBoss == true, AI = mob.MonsterInfo?.AI ?? -1 }, scene.MapControl.MapInfo.Index, Center, settings);
        public void ObjectsChanged() { nextScan = DateTime.MinValue; }
        public void Tick()
        {
            scene.Automation.ProcessFeedback();
            if (!Active) return;
            var reason = EnvironmentReason();
            if (reason != AutoCombatStopReason.None) { Stop(reason, ReasonText(reason)); return; }
            if (epoch != scene.Automation.Coordinator.MapEpoch) { Stop(AutoCombatStopReason.MapChanged, "切换地图，挂机已停止"); return; }
            if (NavigationGrid.Distance(Center, scene.User.CurrentLocation) > settings.Radius + 2)
            { Stop(AutoCombatStopReason.Displaced, "位移超出挂机范围，挂机已停止"); return; }
            if (PauseRequired)
            {
                if (State != AutoCombatState.Paused) pausedAt = Now;
                emptySince = DateTime.MinValue; route = new Point[0]; returnSearch = lootSearch = null;
                Set(AutoCombatState.Paused, "挂机已暂停，等待窗口恢复"); return;
            }
            if (State == AutoCombatState.Paused)
            {
                var paused = Now - pausedAt;
                if (resourceSince != DateTime.MinValue) resourceSince += paused;
                if (blockedSince != DateTime.MinValue) blockedSince += paused;
                if (nextPickUp != DateTime.MinValue) nextPickUp += paused;
                pausedAt = DateTime.MinValue; nextDecision = nextScan = DateTime.MinValue; selector.Reset();
                Set(AutoCombatState.Searching, "恢复挂机，重新检查目标");
            }
            bool continuingSearch = (State == AutoCombatState.Searching && SearchResult == TargetSearchResult.Searching) || returnSearch != null || lootSearch != null;
            if (Now < nextDecision && !continuingSearch) return;
            if (Now >= nextDecision) nextDecision = Now.AddMilliseconds(AutoCombatTiming.DecisionMs);
            if (scene.CombatActions.Busy) { resourceSince = DateTime.MinValue; return; }
            var user = scene.User;
            if (NavigationGrid.Distance(Center, user.CurrentLocation) > settings.Radius)
            { targetId = 0; if (lootId != 0) ClearLoot(); Return(); return; }
            MonsterObject target = Target;
            if (targetId != 0 && !Eligible(target)) { targetId = 0; route = new Point[0]; target = null; }
            if (target != null)
            {
                emptySince = DateTime.MinValue;
                int distance = NavigationGrid.Distance(user.CurrentLocation, target.CurrentLocation);
                bool ranged = UsesRangedAttack;
                if ((!ranged && distance == 1) || (ranged && distance <= Globals.MagicRange))
                {
                    route = new Point[0]; blockedSince = DateTime.MinValue; replans = 0;
                    Fight(target, ranged); return;
                }
                if (plannedTarget != target.CurrentLocation) { route = new Point[0]; targetId = 0; }
                else if (route.Count > 0) { Walk(false); return; }
                else targetId = 0;
            }
            if (TryLoot()) return;
            if (Now >= nextScan)
            {
                selector.Update(Snapshot(), scene.MapControl.MapInfo.Index, Center, user.CurrentLocation, settings);
                nextScan = Now.AddMilliseconds(AutoCombatTiming.IdleScanMs);
            }
            bool range = UsesRangedAttack;
            var grid = scene.Navigation.CreateGrid(p => NavigationGrid.Distance(Center, p) <= settings.Radius);
            SearchResult = selector.Step(Now, user.CurrentLocation, grid, range ? 4 : 1, range ? Math.Min(6, Globals.MagicRange) : 1, range ? Globals.MagicRange : 0);
            if (SearchResult == TargetSearchResult.TargetFound)
            {
                targetId = selector.Target.Id; plannedTarget = selector.Target.Location; route = selector.Path;
                emptySince = resourceSince = DateTime.MinValue; returnSearch = null;
                Set(AutoCombatState.Approaching, "正在接近目标"); Walk(false); return;
            }
            if (SearchResult != TargetSearchResult.NoEligibleKnownTarget)
            {
                emptySince = DateTime.MinValue;
                Set(AutoCombatState.Searching, SearchResult == TargetSearchResult.TemporarilyUnreachable ? "已知怪物暂时不可达" :
                    SearchResult == TargetSearchResult.BudgetDeferred ? "路线计算预算已用完，稍后继续" : "正在计算目标路线"); return;
            }
            if (emptySince == DateTime.MinValue) emptySince = Now;
            if (Now - emptySince < TimeSpan.FromMilliseconds(AutoCombatTiming.EmptyConfirmMs))
            { Set(AutoCombatState.Searching, "正在确认附近没有合格目标"); return; }
            Return();
        }
        private void ClearLoot()
        {
            lootId = 0; lootSearch = null; pickUpAttempts = 0; nextPickUp = DateTime.MinValue;
            route = new Point[0]; blockedSince = DateTime.MinValue; replans = 0;
        }
        private void SkipLoot()
        {
            if (lootId != 0) skippedLoot[lootId] = Now.AddMilliseconds(AutoCombatTiming.PickUpRetryMs);
            ClearLoot();
        }
        private bool TryLoot()
        {
            if (!settings.AutoPickUp) return false;
            var drops = scene.MapControl.Objects.OfType<ItemObject>()
                .Where(x => x.Visible && x.Item != null && NavigationGrid.Distance(Center, x.CurrentLocation) <= settings.Radius).ToArray();
            foreach (uint id in skippedLoot.Keys.Where(id => skippedLoot[id] <= Now || !drops.Any(x => x.ObjectID == id)).ToArray())
                skippedLoot.Remove(id);
            var item = drops.FirstOrDefault(x => x.ObjectID == lootId);
            if (lootId != 0 && item == null) ClearLoot();
            if (item == null)
            {
                item = drops.Where(x => !skippedLoot.ContainsKey(x.ObjectID))
                    .OrderBy(x => NavigationGrid.Distance(scene.User.CurrentLocation, x.CurrentLocation)).ThenBy(x => x.ObjectID).FirstOrDefault();
                if (item == null) return false;
                ClearLoot(); returnSearch = null; selector.Reset(); nextScan = DateTime.MinValue;
                lootId = item.ObjectID;
            }
            emptySince = resourceSince = DateTime.MinValue;
            Set(AutoCombatState.Looting, "正在拾取附近掉落");
            int radius = Math.Max(0, Math.Min(settings.Radius, scene.User.Stats[Stat.PickUpRadius]));
            var current = scene.User.CurrentLocation;
            if (NavigationGrid.Distance(current, item.CurrentLocation) <= radius)
            {
                route = new Point[0]; lootSearch = null;
                if (Now < nextPickUp) return true;
                if (pickUpAttempts >= AutoCombatTiming.MaxPickUpAttempts) { SkipLoot(); return false; }
                if (scene.CombatActions.PickUp(scene.Automation.Coordinator.Context(lootId)) == ActionSubmission.Sent)
                {
                    pickUpAttempts++;
                    nextPickUp = Now.AddMilliseconds(AutoCombatTiming.PickUpResponseMs);
                }
                return true;
            }
            if (route.Count > 0) { Walk(false); return true; }
            if (lootSearch == null)
            {
                var grid = scene.Navigation.CreateGrid(p => NavigationGrid.Distance(Center, p) <= settings.Radius);
                var goals = AutoCombatTargetSelector.Goals(item.CurrentLocation, current, grid, 1, radius).ToList();
                if (grid.CanEnter(item.CurrentLocation)) goals.Add(item.CurrentLocation);
                lootSearch = new NavigationSearch(current, goals, grid.Width, grid.Height, grid.CanEnter)
                { MaxExpandedNodes = 4096, MaxElapsedMilliseconds = 50 };
            }
            if (!lootSearch.Step(2)) return true;
            if (lootSearch.Status != NavigationSearchStatus.Found) { SkipLoot(); return false; }
            route = lootSearch.Path; lootSearch = null; Walk(false); return true;
        }
        private void Fight(MonsterObject target, bool ranged)
        {
            if (scene.AutoSkills.Tick(settings, true)) return;
            if (ranged)
            {
                bool learned = false, nonResource = false;
                foreach (MagicType type in AutoCombatSkillPolicy.Attacks(settings))
                {
                    var magic = scene.CombatActions.Learned(type);
                    if (magic == null) continue;
                    learned = true;
                    var rejection = scene.CombatActions.CheckMagic(magic, scene.User.Class == MirClass.Taoist);
                    if (rejection != CombatRejection.Mana && rejection != CombatRejection.Material) nonResource = true;
                    if (rejection != CombatRejection.None) continue;
                    var context = scene.Automation.Coordinator.Context(target.ObjectID, type);
                    if (scene.CombatActions.Cast(type, target, context) == ActionSubmission.Sent)
                    { resourceSince = DateTime.MinValue; Set(AutoCombatState.Fighting, "正在施法攻击 " + target.Name); }
                    return;
                }
                if (!learned) { Stop(AutoCombatStopReason.Resources, "没有已学会的可用攻击技能，请调整设置"); return; }
                if (!nonResource)
                {
                    if (resourceSince == DateTime.MinValue) resourceSince = Now;
                    if (Now - resourceSince >= TimeSpan.FromMilliseconds(AutoCombatTiming.ResourceWaitMs))
                    { Stop(AutoCombatStopReason.Resources, "持续缺少魔法或符咒，挂机已停止"); return; }
                    Set(AutoCombatState.ResourceWait, "等待魔法或符咒恢复");
                }
                else { resourceSince = DateTime.MinValue; Set(AutoCombatState.Fighting, "等待技能冷却或控制解除"); }
                return;
            }
            resourceSince = DateTime.MinValue;
            var melee = scene.AutoSkills.Melee(settings);
            var intent = scene.Automation.Coordinator.Context(target.ObjectID, melee);
            if (Array.IndexOf(AutoCombatSkillPolicy.Flowers, melee) >= 0) scene.CombatActions.Prepare(melee, intent);
            if (scene.CombatActions.Attack(target, melee, intent) == ActionSubmission.Sent)
            { Set(AutoCombatState.Fighting, "正在攻击 " + target.Name); }
        }
        private void Return()
        {
            var current = scene.User.CurrentLocation;
            if (NavigationGrid.Distance(current, Center) <= 1 && (current == Center || !scene.Navigation.CanCombatEnter(Center)))
            { route = new Point[0]; returnSearch = null; Set(AutoCombatState.Waiting, "附近没有合格目标，中心等待中"); return; }
            if (State != AutoCombatState.Returning) { route = new Point[0]; returnSearch = null; }
            Set(AutoCombatState.Returning, "没有合格目标，正在返回中心");
            if (route.Count > 0) { Walk(true); return; }
            if (returnSearch == null)
            {
                int distance = NavigationGrid.Distance(current, Center);
                var grid = scene.Navigation.CreateGrid(p => NavigationGrid.Distance(Center, p) <= Math.Max(settings.Radius, distance));
                var goals = new List<Point>();
                if (grid.CanEnter(Center)) goals.Add(Center);
                else goals.AddRange(AutoCombatTargetSelector.Goals(Center, current, grid, 1, 1));
                returnSearch = new NavigationSearch(current, goals, grid.Width, grid.Height,
                    p => grid.CanEnter(p) && (distance <= settings.Radius || NavigationGrid.Distance(Center, p) < distance))
                { MaxExpandedNodes = 4096, MaxElapsedMilliseconds = 50 };
            }
            if (!returnSearch.Step(2)) return;
            if (returnSearch.Status != NavigationSearchStatus.Found)
            { Stop(AutoCombatStopReason.ReturnBlocked, "无法返回挂机中心，挂机已停止"); return; }
            route = returnSearch.Path; returnSearch = null; Walk(true);
        }
        private void Walk(bool returning)
        {
            int index = -1;
            for (int i = 0; i < route.Count; i++) if (route[i] == scene.User.CurrentLocation) { index = i; break; }
            if (index < 0 || index + 1 >= route.Count) { route = new Point[0]; return; }
            var start = scene.User.CurrentLocation;
            var destination = route[index + 1];
            var direction = Functions.DirectionFromPoint(start, destination);
            for (int step = 2; step <= scene.MapControl.NavigationStepLimit && index + step < route.Count && scene.Navigation.CanCombatEnter(destination); step++)
            {
                var candidate = route[index + step];
                if (candidate != Functions.Move(start, direction, step) || !scene.Navigation.CanCombatEnter(candidate)) break;
                if (returning && NavigationGrid.Distance(Center, start) > settings.Radius &&
                    NavigationGrid.Distance(Center, candidate) >= NavigationGrid.Distance(Center, destination)) break;
                destination = candidate;
            }
            if (returning && NavigationGrid.Distance(Center, scene.User.CurrentLocation) > settings.Radius &&
                NavigationGrid.Distance(Center, destination) >= NavigationGrid.Distance(Center, scene.User.CurrentLocation))
            { Stop(AutoCombatStopReason.ReturnBlocked, "当前位置无法向中心收敛，挂机已停止"); return; }
            if (!scene.Navigation.CanCombatEnter(destination))
            {
                if (blockedSince == DateTime.MinValue) blockedSince = Now;
                if (Now - blockedSince < TimeSpan.FromMilliseconds(AutoCombatTiming.BlockWaitMs)) return;
                Retry(returning); return;
            }
            Set(returning ? AutoCombatState.Returning : lootId != 0 ? AutoCombatState.Looting : AutoCombatState.Approaching,
                returning ? "正在返回中心" : lootId != 0 ? "正在接近掉落物" : "正在接近目标");
            scene.CombatActions.Move(destination, scene.Automation.Coordinator.Context(lootId != 0 ? lootId : targetId));
        }
        private void Retry(bool returning)
        {
            if (lootId != 0) { SkipLoot(); return; }
            if (blockedSince == DateTime.MinValue) blockedSince = Now;
            replans++; route = new Point[0]; returnSearch = null;
            if (replans > AutoCombatTiming.MaxReplans || Now - blockedSince >= TimeSpan.FromMilliseconds(AutoCombatTiming.NoProgressMs))
            {
                if (returning) Stop(AutoCombatStopReason.ReturnBlocked, "返程持续受阻，挂机已停止");
                else { selector.Skip(targetId, Now); targetId = 0; blockedSince = DateTime.MinValue; replans = 0; }
            }
            else if (!returning) targetId = 0;
        }
        private void Feedback(AutomaticActionFeedback feedback)
        {
            if (!Active || !feedback.Current || feedback.Context.Origin != ActionOrigin.Combat) return;
            if (feedback.Result == ActionFeedbackKind.Timeout || feedback.Result == ActionFeedbackKind.Mismatch)
            { Stop(AutoCombatStopReason.ActionTimeout, "动作确认超时或位置不匹配，挂机已停止"); return; }
            if (feedback.Result == ActionFeedbackKind.Confirmed && feedback.Kind == AutomaticActionKind.Move)
            { blockedSince = DateTime.MinValue; replans = 0; }
            if (feedback.Result == ActionFeedbackKind.Rejected)
            {
                if (feedback.Kind == AutomaticActionKind.Move) Retry(State == AutoCombatState.Returning);
                else Set(AutoCombatState.Fighting, "技能未能执行，稍后重试");
            }
        }
        private void Set(AutoCombatState state, string text)
        { if (State == state && StatusText == text) return; State = state; StatusText = text; Changed?.Invoke(); }
        public void Dispose() { Stop(); scene.Automation.Feedback -= Feedback; scene.Automation.MapInvalidated -= OnMapChanged; Changed = null; }
    }
}
