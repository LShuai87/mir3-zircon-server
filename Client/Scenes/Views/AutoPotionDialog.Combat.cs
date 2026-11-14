using System;
using System.Drawing;
using System.Linq;
using Client.Controls;
using Client.Envir;
using Client.Models.Combat;
using Library;

namespace Client.Scenes.Views
{
    public sealed partial class AutoPotionDialog
    {
        private DXNumberBox combatRadius, combatHealth;
        private DXCheckBox combatSkipBoss, combatPickUp;
        private DXComboBox combatPrimary, combatBackup;
        private DXLabel combatStatus, combatCenter, combatSave, combatPrimaryLabel, combatBackupLabel;
        private DXButton combatStart;
        private int combatCharacter = -1;
        private string combatEndpoint, combatSkillSignature;
        private MirClass combatClass;
        private bool loadingCombat;
        private void BuildCombatTab()
        {
            CombatLabel("活动范围：中心 ±N 格", 12, 18);
            combatRadius = new DXNumberBox { Parent = AutoBattleTab, Location = new Point(172, 16), MinValue = 3, MaxValue = 12, Value = 8, Change = 1 };
            CombatLabel("停止血量（%）", 12, 50);
            combatHealth = new DXNumberBox { Parent = AutoBattleTab, Location = new Point(172, 48), MinValue = 5, MaxValue = 50, Value = 20, Change = 5 };
            combatSkipBoss = new DXCheckBox { Parent = AutoBattleTab, Location = new Point(12, 82), Checked = true, Label = { Text = "跳过首领" } };
            combatPickUp = new DXCheckBox { Parent = AutoBattleTab, Location = new Point(142, 82), Checked = true, Label = { Text = "自动拾取" } };
            combatPrimaryLabel = CombatLabel("主攻击技能", 12, 116);
            combatPrimary = new DXComboBox { Parent = AutoBattleTab, Location = new Point(106, 116), Size = new Size(156, 18), DropDownHeight = 150 };
            combatBackupLabel = CombatLabel("备用技能", 12, 150);
            combatBackup = new DXComboBox { Parent = AutoBattleTab, Location = new Point(106, 150), Size = new Size(156, 18), DropDownHeight = 150 };
            CombatLabel("近战职业自动普攻，技能沿用技能页。", 12, 187);
            combatCenter = CombatLabel("启动位置作为中心", 12, 218);
            combatStatus = CombatLabel("尚未开始", 12, 246);
            combatStatus.AutoSize = false; combatStatus.Size = new Size(252, 42);
            combatStart = new DXButton { Parent = AutoBattleTab, Location = new Point(12, 305), Size = new Size(112, 28), ButtonType = ButtonType.SmallButton, Label = { Text = "开始挂机" } };
            combatStart.MouseClick += (o, e) => ToggleAutoCombat();
            var save = new DXButton { Parent = AutoBattleTab, Location = new Point(146, 305), Size = new Size(112, 28), ButtonType = ButtonType.SmallButton, Label = { Text = "保存设置" } };
            save.MouseClick += (o, e) => SaveCombatSettings();
            combatSave = CombatLabel("关闭窗口后继续；手动操作停止。", 12, 349);
        }
        public void ToggleAutoCombat()
        {
            var scene = GameScene.Game;
            if (scene?.AutoCombat == null || scene.User == null || CEnvir.GameUiOperationsBlocked) return;
            UpdateCombatTab();
            if (scene.AutoCombat.Active)
            {
                scene.AutoCombat.Stop();
                scene.ReceiveChat("[自动战斗] 挂机已停止", MessageType.Hint);
            }
            else
            {
                SaveCombatSettings();
                bool started = scene.AutoCombat.Start(ReadCombatSettings());
                scene.ReceiveChat(started
                    ? "[自动战斗] 挂机已开启，正在寻找附近怪物；无怪时原地等待。"
                    : "[自动战斗] 无法开始挂机：" + scene.AutoCombat.StatusText,
                    started ? MessageType.Hint : MessageType.System);
            }
            UpdateCombatTab();
        }
        private DXLabel CombatLabel(string text, int x, int y) => new DXLabel { Parent = AutoBattleTab, Location = new Point(x, y), Text = text };
        private string Endpoint => Config.IPAddress.Trim().ToLowerInvariant() + ":" + Config.Port;
        public AutoCombatSettings ReadCombatSettings()
        {
            var user = GameScene.Game?.User;
            var settings = new AutoCombatSettings { Class = user?.Class ?? MirClass.Warrior,
                Radius = (int)combatRadius.Value, StopHealthPercent = (int)combatHealth.Value, SkipBosses = combatSkipBoss.Checked, AutoPickUp = combatPickUp.Checked,
                Primary = combatPrimary.SelectedItem is MagicType ? (MagicType)combatPrimary.SelectedItem : MagicType.None,
                Backup = combatBackup.SelectedItem is MagicType ? (MagicType)combatBackup.SelectedItem : MagicType.None,
                BladeStorm = AutoBladeStormSkillCheckBox.Checked, FlamingSword = AutoFlamingSwordSkillCheckBox.Checked,
                Might = AutoMightSkillCheckBox.Checked, MagicShield = AutoMagicShieldSkillCheckBox.Checked, Renounce = AutoRenounceSkillCheckBox.Checked,
                CelestialLight = AutoCelestialLightSkillCheckBox.Checked, FourFlowers = AutoFourFlowerSkillCheckBox.Checked,
                Evasion = AutoEvasionSkillCheckBox.Checked, RagingWind = AutoRagingWindSkillCheckBox.Checked };
            settings.Normalize(settings.Class); return settings;
        }
        private void SaveCombatSettings()
        {
            var user = GameScene.Game?.User;
            if (loadingCombat || user == null) return;
            combatSave.Text = AutoCombatSettingsStore.Save(Endpoint, user.CharacterIndex, ReadCombatSettings()) ? "设置已保存" : "设置保存失败，请检查目录权限";
        }
        private string SkillSignature()
        {
            var scene = GameScene.Game;
            return string.Join(",", (scene.User.Class == MirClass.Wizard ? AutoCombatSkillPolicy.WizardAttacks : scene.User.Class == MirClass.Taoist ? AutoCombatSkillPolicy.TaoistAttacks : new MagicType[0])
                .Where(x => scene.CombatActions.Learned(x) != null).Select(x => ((int)x).ToString()));
        }
        private void RebuildCombatSkills(AutoCombatSettings settings)
        {
            var scene = GameScene.Game; var user = scene.User;
            foreach (var box in new[] { combatPrimary, combatBackup })
            {
                foreach (var child in box.ListBox.Controls.OfType<DXListBoxItem>().ToArray()) child.Dispose();
                new DXListBoxItem { Parent = box.ListBox, Item = MagicType.None, Label = { Text = "无" } };
                foreach (var type in (user.Class == MirClass.Wizard ? AutoCombatSkillPolicy.WizardAttacks : user.Class == MirClass.Taoist ? AutoCombatSkillPolicy.TaoistAttacks : new MagicType[0]).Where(x => scene.CombatActions.Learned(x) != null))
                {
                    var magic = scene.CombatActions.Learned(type);
                    new DXListBoxItem { Parent = box.ListBox, Item = type, Label = { Text = magic?.Info.Name ?? type.ToString() } };
                }
            }
            var learned = (user.Class == MirClass.Wizard ? AutoCombatSkillPolicy.WizardAttacks.Reverse() : AutoCombatSkillPolicy.TaoistAttacks.Reverse()).Where(x => scene.CombatActions.Learned(x) != null).ToArray();
            combatPrimary.SelectedItem = scene.CombatActions.Learned(settings.Primary) != null ? settings.Primary : learned.FirstOrDefault();
            combatBackup.SelectedItem = scene.CombatActions.Learned(settings.Backup) != null && settings.Backup != (MagicType)combatPrimary.SelectedItem ? settings.Backup : MagicType.None;
            combatSkillSignature = SkillSignature();
        }
        public void UpdateCombatTab()
        {
            var scene = GameScene.Game; var user = scene?.User;
            if (user == null) return;
            if (combatCharacter != user.CharacterIndex || combatEndpoint != Endpoint || combatClass != user.Class)
            {
                combatCharacter = user.CharacterIndex; combatEndpoint = Endpoint; combatClass = user.Class; loadingCombat = true;
                var settings = AutoCombatSettingsStore.Load(Endpoint, user.CharacterIndex, user.Class);
                combatRadius.Value = settings.Radius; combatHealth.Value = settings.StopHealthPercent; combatSkipBoss.Checked = settings.SkipBosses; combatPickUp.Checked = settings.AutoPickUp;
                AutoBladeStormSkillCheckBox.Checked = settings.BladeStorm; AutoFlamingSwordSkillCheckBox.Checked = settings.FlamingSword;
                AutoMightSkillCheckBox.Checked = settings.Might; AutoMagicShieldSkillCheckBox.Checked = settings.MagicShield;
                AutoRenounceSkillCheckBox.Checked = settings.Renounce; AutoCelestialLightSkillCheckBox.Checked = settings.CelestialLight;
                AutoFourFlowerSkillCheckBox.Checked = settings.FourFlowers; AutoRagingWindSkillCheckBox.Checked = settings.RagingWind;
                AutoEvasionSkillCheckBox.Checked = settings.Evasion;
                RebuildCombatSkills(settings);
                loadingCombat = false;
            }
            if (combatSkillSignature != SkillSignature()) RebuildCombatSkills(ReadCombatSettings());
            bool running = scene.AutoCombat.Active, ranged = AutoCombatSkillPolicy.Ranged(user.Class);
            combatRadius.Enabled = combatHealth.Enabled = combatSkipBoss.Enabled = combatPickUp.Enabled = !running;
            combatPrimary.Enabled = combatBackup.Enabled = !running && ranged;
            combatPrimary.Visible = combatBackup.Visible = combatPrimaryLabel.Visible = combatBackupLabel.Visible = ranged;
            WarriorSkillPanel.Visible = user.Class == MirClass.Warrior; WizardSkillPanel.Visible = user.Class == MirClass.Wizard;
            TaoistSkillPanel.Visible = user.Class == MirClass.Taoist; AssassinSkillPanel.Visible = user.Class == MirClass.Assassin;
            foreach (var panel in new[] { WarriorSkillPanel, WizardSkillPanel, TaoistSkillPanel, AssassinSkillPanel })
            { panel.Enabled = !running; panel.Location = new Point(3, 10); }
            combatStatus.Text = scene.AutoCombat.StatusText;
            combatStatus.ForeColour = running ? Color.LightGreen :
                scene.AutoCombat.StopReason == AutoCombatStopReason.None || scene.AutoCombat.StopReason == AutoCombatStopReason.Manual
                    ? Color.FromArgb(198, 166, 99) : Color.OrangeRed;
            combatCenter.Text = scene.AutoCombat.Active ? "中心：" + scene.AutoCombat.Center.X + ", " + scene.AutoCombat.Center.Y + "  目标：" + (scene.AutoCombat.Target?.Name ?? "无") : "启动位置作为中心";
            combatStart.Label.Text = scene.AutoCombat.Active ? "停止挂机" : "开始挂机";
        }
    }
}
