using System;
using System.Collections.Generic;
using Client.Envir;
using Client.Models.Automation;
using Client.Scenes;
using Library;

namespace Client.Models.Combat
{
    /// <summary>One scheduler for the existing auxiliary checkboxes and hunting preparation.</summary>
    public sealed class AutoSkillScheduler
    {
        private readonly GameScene scene;
        private DateTime next;
        private readonly Dictionary<MagicType, DateTime> retryAt = new Dictionary<MagicType, DateTime>();
        private bool flowerInitialized;
        private MagicType flower = MagicType.FullBloom, sentFlower;
        private long flowerSession;
        private bool manualFlower;
        private bool flowerAttack, flowerConsumed;
        public AutoSkillScheduler(GameScene scene)
        {
            this.scene = scene;
            scene.Automation.Feedback += Feedback;
        }
        public void Reset() { flower = MagicType.FullBloom; sentFlower = MagicType.None; flowerAttack = flowerConsumed = flowerInitialized = false; retryAt.Clear(); next = DateTime.MinValue; }
        public void FlowerSent(MagicType type, ActionContext context)
        {
            if (Array.IndexOf(AutoCombatSkillPolicy.Flowers, type) < 0) return;
            sentFlower = type; flowerSession = context.Session; manualFlower = !context.Automatic; flowerAttack = flowerConsumed = false;
        }
        private void Feedback(AutomaticActionFeedback feedback)
        {
            if (!feedback.Current || feedback.Context.Session != flowerSession || feedback.Context.Magic != sentFlower ||
                feedback.Kind != AutomaticActionKind.Attack) return;
            if (feedback.Result != ActionFeedbackKind.Confirmed) { sentFlower = MagicType.None; return; }
            flowerAttack = true; AdvanceFlower();
        }
        public void Consumption(MagicType magic)
        {
            if (magic != sentFlower || (!manualFlower && flowerSession != scene.Automation.Coordinator.Session)) return;
            flowerConsumed = true; AdvanceFlower();
        }
        private void InitializeFlower()
        {
            if (flowerInitialized) return;
            flowerInitialized = true;
            if (scene.CombatActions.Learned(flower) != null) return;
            foreach (var type in AutoCombatSkillPolicy.Flowers)
                if (scene.CombatActions.Learned(type) != null) { flower = type; break; }
        }
        private void AdvanceFlower()
        { if (flowerAttack && flowerConsumed) { flower = AutoCombatSkillPolicy.NextFlower(sentFlower); sentFlower = MagicType.None; } }
        public MagicType Melee(AutoCombatSettings settings)
        {
            var user = scene.User;
            if (user.Class == MirClass.Warrior)
            {
                if (settings.BladeStorm && user.CanBladeStorm) return MagicType.BladeStorm;
                if (settings.FlamingSword && user.CanFlamingSword) return MagicType.FlamingSword;
            }
            if (user.Class == MirClass.Assassin && settings.FourFlowers)
            {
                InitializeFlower();
                var magic = scene.CombatActions.Learned(flower);
                if (scene.CombatActions.CheckMagic(magic) == CombatRejection.None) return flower;
            }
            return MagicType.None;
        }
        public bool Tick(AutoCombatSettings settings, bool hunting)
        {
            if (settings == null || scene.User == null || scene.Navigation.Active || scene.CombatActions.Busy || CEnvir.Now < next) return false;
            var user = scene.User;
            if (user.InSafeZone || user.Horse != HorseType.None || !scene.IsEnabled ||
                (CEnvir.Target != null ? !CEnvir.Target.ContainsFocus : System.Windows.Forms.Form.ActiveForm == null) || scene.NPCID != 0 || scene.ConfigBox.IsVisible || scene.ConfigBox.KeyBindWindow.IsVisible || scene.Controls.Exists(x => x.IsVisible && x.Modal)) return false;
            ActionOrigin owner = scene.Automation.Coordinator.Owner;
            if (!hunting && owner != ActionOrigin.Manual) return false;
            if (!hunting) scene.Automation.Coordinator.Claim(ActionOrigin.Auxiliary);
            try
            {
                if (user.Class == MirClass.Warrior)
                {
                    if (settings.BladeStorm && !user.CanBladeStorm && Prepare(MagicType.BladeStorm)) return true;
                    if (settings.FlamingSword && !user.CanFlamingSword && !user.CanBladeStorm && Prepare(MagicType.FlamingSword)) return true;
                    if (settings.Might && Buff(MagicType.Might, BuffType.Might)) return true;
                }
                if (user.Class == MirClass.Wizard)
                {
                    if (settings.MagicShield && Buff(MagicType.MagicShield, BuffType.MagicShield)) return true;
                    if (settings.Renounce && Buff(MagicType.Renounce, BuffType.Renounce)) return true;
                }
                if (user.Class == MirClass.Taoist && settings.CelestialLight && Buff(MagicType.CelestialLight, BuffType.CelestialLight)) return true;
                if (user.Class == MirClass.Assassin)
                {
                    if (settings.Evasion && Buff(MagicType.Evasion, BuffType.Evasion)) return true;
                    if (settings.RagingWind && Buff(MagicType.RagingWind, BuffType.RagingWind)) return true;
                    if (!hunting && settings.FourFlowers)
                    {
                        InitializeFlower();
                        var magic = scene.CombatActions.Learned(flower);
                        if (scene.CombatActions.CheckMagic(magic) == CombatRejection.None) user.AttackMagic = flower;
                    }
                }
                return false;
            }
            finally
            {
                if (!hunting) scene.Automation.Coordinator.Release(ActionOrigin.Auxiliary);
            }
        }
        private bool ReadyToRetry(MagicType magic)
        { DateTime deadline; return !retryAt.TryGetValue(magic, out deadline) || CEnvir.Now >= deadline; }
        private void Backoff(MagicType magic)
        { retryAt[magic] = CEnvir.Now.AddSeconds(2); next = CEnvir.Now.AddMilliseconds(AutoCombatTiming.DecisionMs); }
        private bool Prepare(MagicType magic)
        {
            if (!ReadyToRetry(magic)) return false;
            var result = scene.CombatActions.Prepare(magic, scene.Automation.Coordinator.Context(0, magic));
            if (result != ActionSubmission.Sent) return false;
            Backoff(magic); return true;
        }
        private bool Buff(MagicType magic, BuffType buff)
        {
            if (!ReadyToRetry(magic) || scene.User.VisibleBuffs.Contains(buff)) return false;
            var result = scene.CombatActions.Cast(magic, null, scene.Automation.Coordinator.Context(0, magic), true);
            if (result != ActionSubmission.Sent) return false;
            Backoff(magic); return true;
        }
    }
}
