using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Client.Envir;
using Client.Models.Automation;
using Client.Scenes;
using Client.UserModels;
using Library;
using C = Library.Network.ClientPackets;

namespace Client.Models.Combat
{
    /// <summary>Automation supplies identity and coordinates explicitly; mouse state is never consulted.</summary>
    public sealed class CombatActionService
    {
        private readonly GameScene scene;
        public CombatRejection LastRejection { get; private set; }
        public CombatActionService(GameScene scene) { this.scene = scene; }
        public ClientUserMagic Learned(MagicType type) => scene.User?.Magics.Values.FirstOrDefault(x => x.Info.Magic == type && scene.User.Level >= x.Info.NeedLevel1);
        public bool Ready => scene.User != null && !scene.User.Dead && scene.User.Horse == HorseType.None &&
            !CEnvir.GameUiOperationsBlocked && CEnvir.Connection != null && CEnvir.Connection.Connected && !CEnvir.Connection.Disconnecting;
        public bool Controlled => scene.User != null && ((scene.User.Poison & PoisonType.Paralysis) != 0 ||
            scene.User.Buffs.Any(x => x.Type == BuffType.DragonRepulse || x.Type == BuffType.FrostBite));
        public bool Busy => !Ready || Controlled || scene.Automation.Pending || CEnvir.Now < scene.User.NextActionTime ||
            CEnvir.Now < scene.User.ServerTime || scene.User.ActionQueue.Count != 0;
        // Used by both manual UseMagic and automation; individual manual spell rules remain in UseMagic.
        public CombatRejection CheckSpellState()
        {
            if (scene.User == null || scene.User.Dead || scene.User.Horse != HorseType.None) return CombatRejection.InvalidState;
            if (Controlled || (scene.User.Poison & PoisonType.Silenced) != 0) return CombatRejection.Controlled;
            return CEnvir.Now < scene.User.NextMagicTime ? CombatRejection.Cooldown : CombatRejection.None;
        }
        public CombatRejection CheckMagic(ClientUserMagic magic, bool material = false)
        {
            if (magic == null || scene.User == null || scene.User.Level < magic.Info.NeedLevel1) return CombatRejection.NoSkill;
            var state = CheckSpellState();
            if (state != CombatRejection.None) return state;
            if (CEnvir.Now < magic.NextCast) return CombatRejection.Cooldown;
            if (magic.Cost > scene.User.CurrentMP) return CombatRejection.Mana;
            if (material)
            {
                var amulet = scene.Equipment[(int)EquipmentSlot.Amulet];
                if (amulet == null || amulet.Info.ItemType != ItemType.Amulet || amulet.Info.Shape != 0 || amulet.Count < 1)
                    return CombatRejection.Material;
            }
            return CombatRejection.None;
        }
        public ObjectAction BuildSpell(MagicType type, MirDirection direction, uint target, Point destination) =>
            new ObjectAction(MirAction.Spell, direction, scene.User.CurrentLocation, type,
                new List<uint> { target }, new List<Point> { destination }, false);
        private ActionSubmission Reject(CombatRejection reason)
        { LastRejection = reason; return reason == CombatRejection.Busy ? ActionSubmission.Busy : ActionSubmission.Rejected; }
        private CombatRejection SubmissionState(ActionContext context)
        {
            if (!scene.Automation.Coordinator.IsCurrent(context)) return CombatRejection.InvalidContext;
            if (!Ready) return CombatRejection.InvalidState;
            if (Controlled) return CombatRejection.Controlled;
            return Busy ? CombatRejection.Busy : CombatRejection.None;
        }
        private ActionSubmission Result(ActionSubmission result)
        {
            LastRejection = result == ActionSubmission.Busy ? CombatRejection.Busy :
                result == ActionSubmission.Rejected ? CombatRejection.InvalidState : CombatRejection.None;
            return result;
        }
        public ActionSubmission Move(Point destination, ActionContext context)
        {
            var rejection = SubmissionState(context);
            if (rejection != CombatRejection.None) return Reject(rejection);
            if (!scene.MoveFrame) return Reject(CombatRejection.Busy);
            var start = scene.User.CurrentLocation;
            int distance = Navigation.NavigationGrid.Distance(start, destination);
            if (distance < 1 || distance > scene.MapControl.NavigationStepLimit) return Reject(CombatRejection.OutOfRange);
            var direction = Functions.DirectionFromPoint(start, destination);
            if (Functions.Move(start, direction, distance) != destination) return Reject(CombatRejection.OutOfRange);
            for (int step = 1; step <= distance; step++)
                if (!scene.Navigation.CanCombatEnter(Functions.Move(start, direction, step))) return Reject(CombatRejection.InvalidTarget);
            return Result(scene.User.TryAttemptAction(new ObjectAction(MirAction.Moving, direction, destination, distance, MagicType.None), context));
        }
        // PickUp has no action acknowledgement; floor-object removal remains server authoritative.
        public ActionSubmission PickUp(ActionContext context)
        {
            var rejection = SubmissionState(context);
            if (rejection != CombatRejection.None) return Reject(rejection);
            if (CEnvir.Now <= scene.PickUpTime) return Reject(CombatRejection.Busy);
            if (!CEnvir.TryEnqueue(new C.PickUp())) return Reject(CombatRejection.InvalidState);
            scene.PickUpTime = CEnvir.Now.AddMilliseconds(250);
            return Result(ActionSubmission.Sent);
        }
        public ActionSubmission Attack(MonsterObject target, MagicType magic, ActionContext context)
        {
            var rejection = SubmissionState(context);
            if (rejection != CombatRejection.None) return Reject(rejection);
            if (CEnvir.Now < scene.User.AttackTime) return Reject(CombatRejection.Cooldown);
            if (target == null || target.Dead || !target.Visible || !scene.MapControl.Objects.Contains(target)) return Reject(CombatRejection.InvalidTarget);
            if (Navigation.NavigationGrid.Distance(scene.User.CurrentLocation, target.CurrentLocation) != 1) return Reject(CombatRejection.OutOfRange);
            return Result(scene.User.TryAttemptAction(new ObjectAction(MirAction.Attack,
                Functions.DirectionFromPoint(scene.User.CurrentLocation, target.CurrentLocation), scene.User.CurrentLocation,
                0, magic, Element.None), context));
        }
        public ActionSubmission Cast(MagicType type, MonsterObject target, ActionContext context, bool self = false)
        {
            var rejection = SubmissionState(context);
            if (rejection != CombatRejection.None) return Reject(rejection);
            rejection = CheckMagic(Learned(type), type == MagicType.ExplosiveTalisman || type == MagicType.ImprovedExplosiveTalisman || type == MagicType.CelestialLight);
            if (rejection != CombatRejection.None) return Reject(rejection);
            if (!self && (target == null || target.Dead || !target.Visible || !scene.MapControl.Objects.Contains(target))) return Reject(CombatRejection.InvalidTarget);
            if (!self && !Functions.InRange(scene.User.CurrentLocation, target.CurrentLocation, Globals.MagicRange)) return Reject(CombatRejection.OutOfRange);
            var destination = self ? scene.User.CurrentLocation : target.CurrentLocation;
            var direction = self ? scene.User.Direction : Functions.DirectionFromPoint(scene.User.CurrentLocation, destination);
            return Result(scene.User.TryAttemptAction(BuildSpell(type, direction, self ? scene.User.ObjectID : target.ObjectID, destination), context));
        }
        public ActionSubmission Prepare(MagicType type, ActionContext context)
        {
            var rejection = SubmissionState(context);
            if (rejection != CombatRejection.None) return Reject(rejection);
            rejection = CheckMagic(Learned(type));
            if (rejection != CombatRejection.None) return Reject(rejection);
            if (Array.IndexOf(AutoCombatSkillPolicy.Flowers, type) >= 0)
            { scene.User.AttackMagic = type; LastRejection = CombatRejection.None; return ActionSubmission.PreparedLocal; }
            if (type != MagicType.BladeStorm && type != MagicType.FlamingSword) return Reject(CombatRejection.InvalidTarget);
            if (!CEnvir.TryEnqueue(new C.MagicToggle { Magic = type })) return Reject(CombatRejection.InvalidState);
            scene.Automation.ActionSent(context, AutomaticActionKind.Preparation, scene.User.CurrentLocation, (int)scene.User.Direction, CEnvir.Now);
            LastRejection = CombatRejection.None;
            return ActionSubmission.Sent;
        }
    }
}
