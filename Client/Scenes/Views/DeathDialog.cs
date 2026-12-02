using System.Drawing;
using System.Windows.Forms;
using Client.Controls;
using Client.UserModels;
using Library;
using S = Library.Network.ServerPackets;

namespace Client.Scenes.Views
{
    public sealed class DeathDialog : DXWindow
    {
        public override WindowType Type => WindowType.None;
        public override bool CustomSize => false;
        public override bool AutomaticVisiblity => false;

        public DXButton ReviveButton { get; }
        public DXButton ToSelectButton { get; }
        public DXLabel CauseLabel { get; }
        public DXLabel MapLabel { get; }
        private DXTextBox hiddenTextBox;

        public DeathDialog()
        {
            Visible = false;
            Modal = true;
            Movable = false;
            TitleLabel.Text = "你已经死了";
            TitleLabel.ForeColour = Color.FromArgb(221, 113, 108);
            SetClientSize(new Size(340, 120));

            CauseLabel = new DXLabel
            {
                Parent = this,
                Location = new Point(ClientArea.X + 10, ClientArea.Y + 5),
                Size = new Size(320, 46),
                AutoSize = false,
                ForeColour = Color.FromArgb(235, 221, 201),
                DrawFormat = TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.WordEllipsis | TextFormatFlags.NoPrefix,
                IsControl = false,
            };
            MapLabel = new DXLabel
            {
                Parent = this,
                Location = new Point(ClientArea.X + 10, ClientArea.Y + 53),
                Size = new Size(320, 22),
                AutoSize = false,
                ForeColour = Color.FromArgb(170, 148, 125),
                DrawFormat = TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix,
                IsControl = false,
            };
            ReviveButton = CreateButton(40, "回城复活");
            ToSelectButton = CreateButton(180, "返回角色选择");
        }

        private DXButton CreateButton(int x, string text) => new DXButton
        {
            Parent = this,
            Location = new Point(ClientArea.X + x, ClientArea.Y + 86),
            Size = new Size(120, DefaultHeight),
            Label = { Text = text },
        };

        internal void Centre()
        {
            if (Parent != null)
            {
                // Centre in the upper three quarters of the screen, away from the bottom HUD.
                int y = Parent.Size.Height * 3 / 8 - Size.Height / 2;
                Location = new Point((Parent.Size.Width - Size.Width) / 2, System.Math.Max(0, y));
            }
        }

        internal void ShowDeath()
        {
            Centre();
            Visible = true;
            BringToFront();
            FocusControl = MouseControl = this;
        }

        internal void SetPending(bool pending) => ReviveButton.Enabled = ToSelectButton.Enabled = !pending;

        internal void SetDetails(string mapName, S.DeathRecap recap = null)
        {
            MapLabel.Text = DisplayName(recap?.MapName) ?? DisplayName(mapName) ?? string.Empty;
            string source = DisplayName(recap?.SourceName);
            string owner = DisplayName(recap?.SourceOwnerName);
            CauseLabel.Text = "你倒下了。";
            if (recap?.CauseKind == S.DeathCauseKind.DamageOverTime)
            {
                string effect;
                switch (recap.EffectKind)
                {
                    case PoisonType.Infection: effect = "感染"; break;
                    case PoisonType.Green: effect = "剧毒"; break;
                    case PoisonType.HellFire: effect = "地狱火"; break;
                    default: effect = "持续伤害"; break;
                }
                if (source != null && owner != null) source = $"「{owner}」的{source}";
                else if (source != null) source = $"「{source}」";
                CauseLabel.Text = source == null ? $"{effect}夺走了你的性命。" : $"{source}施下的{effect}夺走了你的性命。";
            }
            else if (recap?.CauseKind == S.DeathCauseKind.DirectDamage && source != null)
            {
                switch (recap.SourceKind)
                {
                    case S.DeathSourceKind.Player: CauseLabel.Text = $"你死于「{source}」之手。"; break;
                    case S.DeathSourceKind.Pet when owner != null: CauseLabel.Text = $"你被「{owner}」的{source}杀死了。"; break;
                    default: CauseLabel.Text = $"你被{source}杀死了。"; break;
                }
            }
        }

        private static string DisplayName(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            value = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (value.Length <= 24) return value;
            return value.Substring(0, char.IsHighSurrogate(value[23]) ? 23 : 24) + "…";
        }

        public override void OnIsVisibleChanged(bool oldValue, bool newValue)
        {
            base.OnIsVisibleChanged(oldValue, newValue);
            if (newValue)
            {
                hiddenTextBox = DXTextBox.ActiveTextBox;
                DXTextBox.ActiveTextBox = null;
            }
            else
            {
                var previous = hiddenTextBox;
                hiddenTextBox = null;
                if (DXTextBox.ActiveTextBox == null && previous != null && !previous.IsDisposed && previous.IsVisible &&
                    previous.TextBox != null && !previous.TextBox.IsDisposed && Parent != null && !Parent.IsDisposed)
                    DXTextBox.ActiveTextBox = previous;
            }
        }

        public override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) Visible = false;
            e.Handled = true;
        }

        public override void OnKeyPress(KeyPressEventArgs e) => e.Handled = true;
        public override void OnKeyUp(KeyEventArgs e) => e.Handled = true;
    }
}
