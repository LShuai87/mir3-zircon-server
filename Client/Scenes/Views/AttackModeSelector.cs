using System.Drawing;
using System.Windows.Forms;
using Client.Controls;
using Client.Envir;
using Library;

namespace Client.Scenes.Views
{
    // A scene sibling so the popup can extend left of the minimap without clipping
    // or enlarging the map's input rectangle.
    public sealed class AttackModeSelector : DXControl
    {
        private const int Width = 60, RowHeight = 18;
        private readonly DXButton toggle;
        private readonly DXControl menu;
        private readonly DXButton[] options;
        private static readonly string[] Captions = { "和平攻击", "编组攻击", "行会攻击", "善恶对攻", "全体攻击" };
        public bool Showing => menu.Visible;
        public Rectangle ExpandedDisplayArea => new Rectangle(DisplayArea.Location, new Size(Width, RowHeight * (Captions.Length + 1)));

        public AttackModeSelector()
        {
            Sort = true;
            DrawTexture = false;
            Size = new Size(Width, RowHeight);
            toggle = CreateButton(this, string.Empty, Point.Empty);
            toggle.Hint = "切换攻击模式（Ctrl+H）";
            toggle.MouseClick += (sender, args) =>
            {
                if (args.Button != MouseButtons.Left || !Enabled) return;
                if (Showing) Close();
                else
                {
                    menu.Visible = true;
                    Size = new Size(Width, RowHeight * (Captions.Length + 1));
                    BringToFront();
                }
            };
            menu = new DXControl
            {
                Parent = this, Location = new Point(0, RowHeight), Size = new Size(Width, RowHeight * Captions.Length),
                DrawTexture = true, BackColour = Color.FromArgb(18, 16, 10), Border = true,
                BorderColour = Color.FromArgb(132, 107, 65), Visible = false
            };
            options = new DXButton[Captions.Length];
            for (int i = 0; i < options.Length; i++)
            {
                AttackMode mode = (AttackMode)i;
                var option = options[i] = CreateButton(menu, Captions[i], new Point(0, i * RowHeight));
                option.Border = false;
                if (mode == AttackMode.WarRedBrown) option.Hint = "红名模式：攻击红名、褐名及行会战敌对目标";
                option.MouseEnter += (sender, args) => option.BackColour = Color.FromArgb(68, 53, 26);
                option.MouseLeave += (sender, args) => option.BackColour = Color.FromArgb(18, 16, 10);
                option.MouseClick += (sender, args) =>
                {
                    if (args.Button != MouseButtons.Left) return;
                    Close();
                    GameScene.Game?.ChangeAttackMode(mode);
                };
            }
        }

        private DXButton CreateButton(DXControl parent, string caption, Point location)
        {
            var button = new DXButton
            {
                Parent = parent, Location = location, Size = new Size(Width, RowHeight),
                DrawImage = false, DrawTexture = true, BackColour = Color.FromArgb(18, 16, 10),
                Border = true, BorderColour = Color.FromArgb(132, 107, 65), CanBePressed = false
            };
            button.Label.Location = Point.Empty;
            button.Label.Size = button.Size;
            button.Label.Text = caption;
            button.Label.ForeColour = Color.FromArgb(211, 194, 146);
            button.Label.DrawFormat = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
            return button;
        }

        public void RefreshMode()
        {
            var scene = GameScene.Game;
            var user = scene?.User;
            Enabled = user != null && !scene.Observer && !CEnvir.GameUiOperationsBlocked;
            int selected = user == null ? 0 : (int)user.AttackMode;
            toggle.Label.Text = selected >= 0 && selected < Captions.Length ? Captions[selected] : "攻击模式";
            toggle.Label.ForeColour = Color.Yellow;
            for (int i = 0; i < options.Length; i++)
                options[i].Label.ForeColour = i == selected ? Color.Yellow : Color.FromArgb(211, 194, 146);
            if (!Enabled || !IsVisible) Close();
        }

        public void Close()
        {
            menu.Visible = false;
            Size = new Size(Width, RowHeight);
        }

        public void DismissOutside(Point point)
        {
            if (Showing && !DisplayArea.Contains(point)) Close();
        }
    }
}
